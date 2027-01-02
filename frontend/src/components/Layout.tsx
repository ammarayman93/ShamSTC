import { useEffect, useState } from 'react';
import { Outlet, useNavigate, useLocation, Link as RouterLink } from 'react-router-dom';
import {
    AppBar,
    Alert,
    Box,
    Drawer,
    IconButton,
    List,
    ListItem,
    ListItemButton,
    ListItemIcon,
    ListItemText,
    Toolbar,
    Typography,
    Avatar,
    Menu,
    MenuItem,
    Badge,
    Button,
    Tooltip,
    Divider,
    useTheme,
    useMediaQuery,
    alpha,
    Stack,
    Collapse,
    Snackbar,
} from '@mui/material';
import {
    Menu as MenuIcon,
    Close as CloseIcon,
    Dashboard as DashboardIcon,
    LocalPolice as OpsIcon,
    People as PeopleIcon,
    AttachMoney as MoneyIcon,
    Receipt as ReceiptIcon,
    TrendingUp as TrendingUpIcon,
    Logout as LogoutIcon,
    Notifications as NotificationsIcon,
    Settings as SettingsIcon,
    Inventory as InventoryIcon,
    ShoppingCart as ShoppingCartIcon,
    LocalMall as LocalMallIcon,
    Description as DescriptionIcon,
    Help as HelpIcon,
    DarkMode as DarkModeIcon,
    LightMode as LightModeIcon,
    AccountTree as AccountTreeIcon,
    AccountBalanceWallet as AccountBalanceWalletIcon,
    AccountBalance as AccountBalanceIcon,
    Storefront as StorefrontIcon,
    Category as CategoryIcon,
    ExpandLess,
    ExpandMore,
    Wifi as WifiIcon,
    Router as RouterIcon,
    Hub as HubIcon,
    CellTower as TowerIcon,
    LocationCity as BranchIcon,
    Cable as CableIcon,
    SettingsInputAntenna as PointIcon,
    Radar as RadioIcon,
    NewReleases as DiscoveryIcon,
    MergeType as MergeIcon,
    Diversity3 as ResellersIcon,
    CardMembership as SubscriptionIcon,
    History as HistoryIcon,
    Chat as ChatIcon,
    MenuBook as MenuBookIcon,
    Assessment as LedgerReportsIcon,
    FileUpload as FileUploadIcon,
    ErrorOutline as ErrorOutlineIcon,
    WarningAmber as WarningAmberIcon,
    InfoOutlined as InfoOutlinedIcon,
    Fingerprint as FingerprintIcon,
    Badge as EmployeeIcon,
    EventAvailable as AttendanceIcon,
    Payments as PayrollIcon,
    RequestQuote as QuotationIcon,
    Weekend as LeavesIcon,
    AccountTree as OrgIcon,
    Warehouse as WarehouseIcon,
    Storage as StockBoardIcon,
    HistoryToggleOff as MovementsIcon,
    RuleFolder as ReconciliationIcon,
    WifiTethering as SessionsIcon,
    GridOn as IpamIcon,
    Timeline as TrafficIcon,
    ViewKanban as TaskBoardIcon,
    FactCheck as AuthLogIcon,
    Savings as SavingsIcon,
    PendingActions as ReceivablesIcon,
    Insights as AnalyticsIcon,
    ListAlt as NasIcon,
    VpnKey as SecretsIcon,
} from '@mui/icons-material';
import { useAuth } from '../context/AuthContext';
import { useTheme as useAppTheme } from '../context/ThemeContext';
import { BrandMark, BrandTagline } from './Brand';
import PageErrorBoundary from './PageErrorBoundary';
import { ConfirmProvider } from './Confirm';
import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { clearUnreadLists, unreadListsText, useUnreadLists } from '../services/readState';

const drawerWidth = 280;

type ServerAlert = {
    id: string;
    title: string;
    message: string;
    type: string;
    time: string;
    count?: number;
    // وجهَةٌ صريحةٌ لإشعارٍ محفوظٍ في السجلّ؛ الباقي يُوجَّه بمبدئه من ALERT_ROUTE.
    link?: string;
};

const ALERT_TONE: Record<string, { color: 'error' | 'warning' | 'info'; Icon: typeof WarningAmberIcon }> = {
    danger: { color: 'error', Icon: ErrorOutlineIcon },
    warning: { color: 'warning', Icon: WarningAmberIcon },
    info: { color: 'info', Icon: InfoOutlinedIcon },
};

// معرّفات /dashboard/notifications تبدأ باسم المصدر → نوجّه المستخدم للمكان الصحيح
const ALERT_ROUTE: Record<string, string> = {
    expiring: '/clients',
    overdue: '/invoices',
    lowstock: '/inventory',
};

const READ_KEY = 'shamstc.notificationsRead';

// بادئةُ ما له سطرٌ في القاعدة: «alert-7» إشعارٌ كُتب لصاحبه، و«expiring-20261116»
// رقمٌ استنتجته الشاشة الآن. الثاني يُعلَّم مقروءاً في المتصفّح، والأول في السجلّ.
const PERSISTED = 'alert-';
const isPersisted = (a: ServerAlert) => a.id.startsWith(PERSISTED);

const loadReadIds = (): string[] => {
    try {
        const raw = localStorage.getItem(READ_KEY);
        const parsed = raw ? JSON.parse(raw) : [];
        return Array.isArray(parsed) ? parsed.filter((x) => typeof x === 'string') : [];
    } catch {
        return [];
    }
};

const rememberRead = (ids: string[]) => {
    const trimmed = Array.from(new Set(ids)).slice(-60);
    localStorage.setItem(READ_KEY, JSON.stringify(trimmed));
    return trimmed;
};

type MenuLeaf = {
    path: string;
    label: string;
    icon: React.ReactNode;
    /** إن وُجدت يُعرض العنصر فقط إن امتلك المستخدم أحدها */
    permissions?: string[];
    /** قيود الدور مستقلة عن الصلاحيات لأن المدير يتجاوز فحصها */
    adminOnly?: boolean;
};

type MenuGroup = {
    key: string;
    label: string;
    icon: React.ReactNode;
    children: MenuLeaf[];
    permissions?: string[];
};

type MenuEntry =
    | { type: 'item'; path: string; label: string; icon: React.ReactNode; permissions?: string[]; adminOnly?: boolean }
    | { type: 'group'; group: MenuGroup };

/**
 * قرارُ الظهورِ في دالةٍ واحدةٍ لا في حلقةِ الرسمِ: البوابةُ التي لا تُختبَرُ وحدَها
 * تُختبَرُ بالمتصفحِ أو لا تُختبَرُ. الترتيبُ مقصودٌ — «مقصورٌ على الإدارةِ» يُسألُ
 * قبلَ القائمةِ الفارغةِ، وإلا صارَت الشاشةُ الإداريةُ بلا متطلباتٍ مفتوحةً للجميعِ.
 */
export function menuEntryVisible(
    perms: string[] | undefined,
    adminOnly: boolean | undefined,
    isAdmin: boolean,
    hasAny: (...codes: string[]) => boolean
): boolean {
    if (adminOnly) return isAdmin;
    if (!perms || perms.length === 0) return true;
    if (isAdmin) return true;
    return hasAny(...perms);
}

export const menuStructure: MenuEntry[] = [
    {
        type: 'item',
        path: '/dashboard',
        label: 'الصفحة الرئيسية',
        icon: <DashboardIcon />,
        permissions: ['dashboard.view'],
    },
    {
        type: 'item',
        path: '/ops',
        label: 'غرفة العمليات — اليوم',
        icon: <OpsIcon />,
        permissions: ['requests.view', 'tickets.view', 'dashboard.view'],
    },
    {
        type: 'item',
        path: '/tasks',
        label: 'لوحة المهام',
        icon: <TaskBoardIcon />,
        permissions: ['requests.view', 'tickets.view'],
    },
    {
        type: 'group',
        group: {
            key: 'internet',
            label: 'الإنترنت',
            icon: <WifiIcon />,
            children: [
                { path: '/clients', label: 'العملاء', icon: <PeopleIcon />, permissions: ['clients.view'] },
                { path: '/subscriber-import', label: 'استيراد المشتركين', icon: <FileUploadIcon />, permissions: ['clients.import'] },
                { path: '/clients/duplicates', label: 'المكرّرون والدمج', icon: <MergeIcon />, permissions: ['clients.duplicates'] },
                { path: '/plans', label: 'الباقات', icon: <ReceiptIcon />, permissions: ['plans.view', 'plans.manage'] },
                { path: '/mikrotik-devices', label: 'أجهزة المايكروتيك', icon: <RouterIcon />, permissions: ['mikrotik.view', 'mikrotik.manage'] },
                { path: '/mikrotik-discovery', label: 'مايكروتيك جديد', icon: <DiscoveryIcon />, permissions: ['mikrotik.view', 'mikrotik.manage'] },
                // البواباتُ الأربعةُ تُسمّي رمزَ بابِ القراءةِ لا رمزَ المايكروتيك: الشاشةُ
                // لا تقرأُ من الراوترِ بل من جردِ الشبكةِ، فالدعمُ كانَ يرى الأبراجَ ثمَّ
                // يُطرَدُ عندَ أوَّلِ طلبٍ، والفنيُّ صاحبُ الرمزِ لا يرى القائمةَ أصلاً.
                { path: '/topology', label: 'طوبولوجيا الشبكة', icon: <HubIcon />, permissions: ['network.inventory.manage'] },
                { path: '/towers', label: 'الأبراج وتقرير 360', icon: <TowerIcon />, permissions: ['network.inventory.manage'] },
                { path: '/ptp-links', label: 'وصلات PTP', icon: <CableIcon />, permissions: ['ptp.view'] },
                { path: '/distribution-points', label: 'نقاط التوزيع', icon: <PointIcon />, permissions: ['network.inventory.manage'] },
                { path: '/radios', label: 'أجهزة الراديو', icon: <RadioIcon />, permissions: ['radio.view', 'radio.manage'] },
                { path: '/radios/history', label: 'سجل الراديو', icon: <RadioIcon />, permissions: ['radio.view'] },
                { path: '/radios/alerts', label: 'تنبيهات الراديو وقواعدها', icon: <RadioIcon />, permissions: ['radio.view'] },
                { path: '/radios/firmware', label: 'النسخ والقدرات', icon: <RadioIcon />, permissions: ['radio.view'] },
                { path: '/radios/impact', label: 'محاكي تأثير الأعطال', icon: <HubIcon />, permissions: ['radio.view'] },
                { path: '/network-traffic', label: 'لوحة المرور', icon: <TrafficIcon />, permissions: ['network.monitor'] },
                // الخريطةُ صفحةٌ قائمةُ نفسِها لا تبويبٌ: تُفتحُ مباشرةً وقتَ العطلِ، والقائمةُ من دقيقتينِ
                // ثلاثٌ فلا تُثقَلُ بدخولٍ ثالثٍ في مجموعةِ الشبكةِ.
                { path: '/tower-map', label: 'خريطة الأبراج', icon: <TowerIcon />, permissions: ['network.monitor'] },
                // التحليلاتُ قراءةٌ من تلخيصٍ لا من الهواء: لا تفصلُ أحداً ولا تلمسُ راوتراً،
                // لذلكَ حقُّها واحدٌ ولا تُجمَعُ معَ لوحةِ المرورِ في ورقةٍ واحدةٍ.
                { path: '/analytics', label: 'لوحاتُ التحليلِ', icon: <AnalyticsIcon />, permissions: ['analytics.view'] },
                { path: '/radius-sessions', label: 'جلسات RADIUS الحيّة', icon: <SessionsIcon />, permissions: ['radius.view', 'radius.disconnect', 'radius.boost'] },
                // جدولُ nas هو بابُ الراديوس على الراوتر: لوحةٌ تُرى فيها السطورُ وتُكتب،
                // لا خانةٌ مخفيّةٌ داخل صفحةِ الأجهزة، لأنّ ما فيها يقرّرُ القبولَ والرفضَ.
                { path: '/radius-nas', label: 'جدول NAS (RADIUS)', icon: <NasIcon />, permissions: ['mikrotik.view', 'mikrotik.manage'] },
                { path: '/ip-pools', label: 'مجمّعات العناوين', icon: <IpamIcon />, permissions: ['ipam.view', 'ipam.manage'] },
                { path: '/branches', label: 'الفروع والمدن', icon: <BranchIcon />, permissions: ['clients.view', 'mikrotik.view'] },
                { path: '/invoices', label: 'فواتير الاشتراك', icon: <DescriptionIcon />, permissions: ['invoices.view'] },
            ],
        },
    },
    {
        type: 'group',
        group: {
            key: 'accounting',
            label: 'المحاسبة',
            icon: <AccountBalanceIcon />,
            children: [
                { path: '/journal', label: 'دفتر اليومية', icon: <MenuBookIcon />, permissions: ['accounts.view', 'accounts.manage'] },
                { path: '/ledger-reports', label: 'ميزان المراجعة والقوائم', icon: <LedgerReportsIcon />, permissions: ['accounts.view', 'accounts.manage'] },
                // الاستيرادُ يُسمَّى برمزِ بابِهِ لا برمزِ شاشةِ الحساباتِ: «accounts.manage»
                // يقرؤُهُ محاسبٌ كانَ يرفَضُ عليهِ الطلبُ ٤٠٣، فتُرى الشاشةُ ولا تُفتحُ.
                // استيرادُ الدفاترِ بابٌ بأربعِ فعلٍ ورمزٍ واحدٍ لا يملكُهُ قالبٌ: المحاسبُ
                // كانَ يدخلُ الشاشةَ من القائمةِ فيُقفلُ وجهُ القالبِ في وجهِهِ برقمٍ أحمرَ.
                { path: '/ledger-import', label: 'استيراد الدفاتر', icon: <FileUploadIcon />, permissions: ['ledger.import'] },
                { path: '/financial', label: 'المالية', icon: <MoneyIcon />, permissions: ['reports.financial', 'reports.view'] },
                // الذممُ شاشةُ قراءةٍ لا تحصيلٍ: من أرادَ إسقاطَ سطرٍ رجعَ إلى الفواتيرِ
                // وسجَّلَ قبضاً، فلا رقمٌ يُعدَّلُ في عرضٍ لا مستندَ خلفَهُ.
                { path: '/receivables', label: 'الذمم والمطالبات', icon: <ReceivablesIcon />, permissions: ['invoices.view'] },
                { path: '/accounts', label: 'شجرة الحسابات', icon: <AccountTreeIcon />, permissions: ['accounts.view', 'accounts.manage'] },
                { path: '/cash-boxes', label: 'الصناديق', icon: <AccountBalanceWalletIcon />, permissions: ['cashboxes.view', 'cashboxes.manage'] },
                { path: '/settlements', label: 'تصفية العُهد', icon: <SavingsIcon />, permissions: ['cashboxes.view', 'cashboxes.manage', 'cashboxes.settle'] },
                { path: '/resellers', label: 'الموزعون والمحفظات', icon: <ResellersIcon />, permissions: ['accounts.view'] },
                { path: '/cash-flow', label: 'حركة الصناديق', icon: <AccountBalanceIcon />, permissions: ['cashboxes.view'] },
                { path: '/materials', label: 'بطاقة المادة', icon: <CategoryIcon /> },
                { path: '/purchase-invoices', label: 'فواتير المشتريات', icon: <ShoppingCartIcon />, permissions: ['purchases.view', 'purchases.manage'] },
                { path: '/sales-invoices', label: 'فواتير المبيعات', icon: <StorefrontIcon />, permissions: ['sales.view', 'sales.manage'] },
                { path: '/quotations', label: 'عروض الأسعار', icon: <QuotationIcon />, permissions: ['sales.view', 'sales.manage'] },
                { path: '/inventory', label: 'المخزون', icon: <InventoryIcon /> },
                { path: '/warehouses', label: 'المستودعات', icon: <WarehouseIcon />, permissions: ['warehouses.view', 'warehouses.manage'] },
                { path: '/stock', label: 'أرصدة المستودعات', icon: <StockBoardIcon />, permissions: ['stock.view'] },
                { path: '/stock-movements', label: 'سجل حركة المادة', icon: <MovementsIcon />, permissions: ['stock.movements', 'stock.transfer'] },
                { path: '/stock-reconciliation', label: 'مطابقة الجرد', icon: <ReconciliationIcon />, permissions: ['stock.view'] },
                { path: '/purchases', label: 'المشتريات', icon: <ShoppingCartIcon />, permissions: ['purchases.view', 'purchases.manage'] },
                { path: '/sales', label: 'المبيعات', icon: <LocalMallIcon />, permissions: ['sales.view', 'sales.manage'] },
            ],
        },
    },
    {
        type: 'group',
        group: {
            key: 'hr',
            label: 'الموظفون والرواتب',
            icon: <FingerprintIcon />,
            children: [
                { path: '/hr/employees', label: 'الموظفون والورديات', icon: <EmployeeIcon />, permissions: ['hr.employees.view', 'hr.employees.manage'] },
                { path: '/hr/attendance', label: 'الدوام والبصمات', icon: <AttendanceIcon />, permissions: ['hr.attendance.view', 'hr.attendance.manage'] },
                { path: '/hr/payroll', label: 'مسير الرواتب', icon: <PayrollIcon />, permissions: ['hr.payroll.view', 'hr.payroll.manage'] },
                { path: '/hr/leaves', label: 'الإجازات والأرصدة', icon: <LeavesIcon />, permissions: ['hr.leaves.view', 'hr.leaves.manage', 'hr.leaves.approve'] },
                { path: '/hr/departments', label: 'الهيكل التنظيمي', icon: <OrgIcon />, permissions: ['hr.departments.view', 'hr.departments.manage'] },
                { path: '/hr/devices', label: 'أجهزة البصمة', icon: <RouterIcon />, permissions: ['hr.devices.view'] },
            ],
        },
    },
    {
        type: 'item',
        path: '/users',
        label: 'المستخدمين',
        permissions: ['users.view', 'users.manage'],
        icon: <PeopleIcon />,
    },
    {
        type: 'item',
        path: '/audit',
        label: 'سجل التدقيق',
        permissions: ['audit.view'],
        icon: <HistoryIcon />,
    },
    {
        type: 'item',
        path: '/audit/auth',
        label: 'الدخول والتفعيل',
        permissions: ['audit.view'],
        icon: <AuthLogIcon />,
    },
    // الشاشةُ للأدمنِ وحدَهُ بلا حقٍّ مسمّى هنا: القرارُ في الدورِ وفي بيئةِ الخادمِ معاً،
    // فلو سُمِّيَ حقٌّ لظنَّ القارئُ أنّ صلاحيةً ناقصةٌ عندَهُ، والبابُ في الحقيقةِ متغيّرُ بيئة.
    {
        type: 'item',
        path: '/secrets',
        label: 'الأسرار وكلمات السر',
        adminOnly: true,
        icon: <SecretsIcon />,
    },
    {
        type: 'item',
        path: '/messages',
        label: 'رسائل المشتركين',
        permissions: ['messaging.view', 'messaging.manage'],
        icon: <ChatIcon />,
    },
    {
        type: 'item',
        path: '/tickets',
        label: 'تذاكر الدعم',
        permissions: ['tickets.view', 'tickets.manage'],
        icon: <HelpIcon />,
    },
    {
        type: 'item',
        path: '/client-requests',
        label: 'طلبات العملاء',
        permissions: ['requests.view', 'requests.manage'],
        icon: <LocalMallIcon />,
    },
    {
        type: 'item',
        path: '/reports',
        label: 'التقارير',
        permissions: ['reports.view', 'reports.financial'],
        icon: <TrendingUpIcon />,
    },
    {
        type: 'item',
        path: '/settings',
        label: 'الإعدادات',
        permissions: ['settings.manage'],
        icon: <SettingsIcon />,
    },
];

export default function Layout() {
    const [mobileOpen, setMobileOpen] = useState(false);
    const [desktopOpen, setDesktopOpen] = useState(true);
    const [anchorEl, setAnchorEl] = useState<null | HTMLElement>(null);
    const [notifAnchor, setNotifAnchor] = useState<null | HTMLElement>(null);
    const [alerts, setAlerts] = useState<ServerAlert[]>([]);
    const [readIds, setReadIds] = useState<string[]>(loadReadIds);
    // تعليمُ «مقروءٍ» كتابةٌ في السجلِّ لا في المتصفِّحِ وحدَهُ: إذا سقطتْ وجبَ أن تُرى،
    // وإلا مضى الموظفُ يعتقدُ أنَّ الخبرَ طُويَ من كلِّ جهازٍ وهو يعودُ من الآخرِ.
    const [alertMarkFail, setAlertMarkFail] = useState('');
    const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({
        internet: true,
        accounting: false,
        hr: false,
    });
    const { user, logout, isAdmin, permissionsUnknown, hasAnyPermission, hasPermission } = useAuth();
    const unreadLists = useUnreadLists();
    const { isDarkMode, toggleTheme } = useAppTheme();
    const theme = useTheme();
    const navigate = useNavigate();
    const location = useLocation();
    const isDesktop = useMediaQuery(theme.breakpoints.up('sm'));
    const reduceMotion = useMediaQuery('(prefers-reduced-motion: reduce)');
    const drawerOpen = isDesktop ? desktopOpen : mobileOpen;
    const drawerDuration = reduceMotion ? 0 : theme.transitions.duration.standard;
    const drawerLabel = drawerOpen ? 'إغلاق القائمة الرئيسية' : 'فتح القائمة الرئيسية';

    // Close on all navigation (including browser history) and breakpoint changes.
    useEffect(() => {
        setMobileOpen(false);
    }, [location, isDesktop]);

    useEffect(() => {
        const activeGroup = menuStructure.find((entry) =>
            entry.type === 'group' && entry.group.children.some((child) =>
                location.pathname === child.path || location.pathname.startsWith(child.path + '/')));
        if (activeGroup?.type === 'group') {
            setOpenGroups((prev) => ({ ...prev, [activeGroup.group.key]: true }));
        }
    }, [location.pathname]);

    const handleDrawerClose = () => setMobileOpen(false);
    const handleDrawerToggle = () => {
        if (isDesktop) setDesktopOpen((open) => !open);
        else setMobileOpen((open) => !open);
    };
    const handleMenuOpen = (e: React.MouseEvent<HTMLElement>) => setAnchorEl(e.currentTarget);
    const handleMenuClose = () => setAnchorEl(null);
    const handleNotifOpen = (e: React.MouseEvent<HTMLElement>) => setNotifAnchor(e.currentTarget);
    const handleNotifClose = () => setNotifAnchor(null);

    const unseenAlerts = alerts.filter((a) => !readIds.includes(a.id));

    const loadAlerts = async () => {
        // التنبيهات أرقام على مستوى الشركة، والنقطة للstaff فقط — بوابة العميل تُرجع 403
        if ((user?.type || '').toLowerCase() === 'client') return;
        try {
            const res = await api.get('/dashboard/notifications');
            const list = res.data?.data ?? [];
            setAlerts(Array.isArray(list) ? list : []);
        } catch {
            // الجرس غير حرج: نُبقي آخر قائمة معروفة بدل إزعاج المستخدم
        }
    };

    useEffect(() => {
        loadAlerts();
        // الجرسُ يعملُ في كلِّ شاشةٍ وفي كلِّ تبويبٍ مفتوح: بلا حاجزِ الاختباءِ كانَ
        // كلُّ موظفٍ نسيَ اللوحةَ مفتوحةً يسألُ قائمةَ التنبيهاتِ كلَّ دقيقةٍ أبداً.
        return startIdlePoll(loadAlerts, 60000);
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [user?.type]);

    const markReadFailure = (e: any): string => {
        const status = e?.response?.status;
        if (status === 403) return 'لا صلاحيةَ لتعليم الإشعارات مقروءةً في السجل: ستعود إليك من أي جهازٍ آخر.';
        const why = status ? `رمز ${status}` : (e?.message ? 'تعذّر الاتصال' : 'خطأ غير مسمّى');
        return `لم يُسجَّل تعليم الإشعارات في السجل (${why}). الجهاز علّمها محلياً فقط، فتعود من جهازٍ آخر أو بعد تحديث القائمة.`;
    };

    const markAllAlertsRead = () => {
        setReadIds(rememberRead([...readIds, ...alerts.map((a) => a.id)]));
        setAlertMarkFail('');
        // سطرٌ محفوظٌ في السجلّ لا يُمحى بـlocalStorage جهازٍ واحد: بلا هذه الدعوة يعود
        // الجرسُ من الحاسوب الآخر بعد كل «اقرأ الكل».
        if (alerts.some(isPersisted)) {
            api.post('/alerts/read-all').catch((e) => setAlertMarkFail(markReadFailure(e)));
        }
    };

    const openAlert = (alert: ServerAlert) => {
        setReadIds(rememberRead([...readIds, alert.id]));
        setNotifAnchor(null);
        if (isPersisted(alert)) {
            setAlertMarkFail('');
            api.post(`/alerts/${alert.id.slice(PERSISTED.length)}/read`)
                .catch((e) => setAlertMarkFail(markReadFailure(e)));
            navigate(alert.link || '/towers');
            return;
        }
        const route = ALERT_ROUTE[alert.id.split('-')[0]];
        if (route) navigate(route);
    };
    const handleLogout = () => {
        logout();
        navigate('/login');
    };

    const toggleGroup = (key: string) => {
        setOpenGroups((prev) => ({ ...prev, [key]: !prev[key] }));
    };

    const canSee = (perms?: string[], adminOnly = false) => {
        try {
            const admin = isAdmin || (user?.role || '').toLowerCase() === 'admin';
            // القرارُ كلُّهُ في menuEntryVisible المُصدَّرةِ فلا منطقَ مزدوجَ: ما يرسمُ
            // القائمةِ هو ما يُختبَرُ وحدَهُ. غيابُ الدالةِ حمايةُ رسمٍ لا قرارُ صلاحيةٍ،
            // فيُلبَسُ صفةُ «لا يملكُ شيئاً» ثمَّ تُسألُ القاعدةُ.
            const hasAny = typeof hasAnyPermission === 'function' ? hasAnyPermission : () => false;
            return menuEntryVisible(perms, adminOnly, admin, hasAny);
        } catch {
            return false;
        }
    };

    const visibleMenu: MenuEntry[] = menuStructure
        .map((entry) => {
            if (entry.type === 'item') {
                return canSee(entry.permissions, entry.adminOnly) ? entry : null;
            }
            const children = entry.group.children.filter((c) => canSee(c.permissions, c.adminOnly));
            if (children.length === 0) return null;
            return { type: 'group' as const, group: { ...entry.group, children } };
        })
        .filter(Boolean) as MenuEntry[];

    const isActive = (path: string) =>
        location.pathname === path || location.pathname.startsWith(path + '/');

    const navButtonSx = (active: boolean) => ({
        borderRadius: 3,
        py: 1,
        minHeight: 44,
        textAlign: 'start',
        transition: theme.transitions.create(['background-color', 'color'], {
            duration: reduceMotion ? 0 : theme.transitions.duration.shortest,
        }),
        '&.Mui-focusVisible': {
            outline: `2px solid ${theme.palette.primary.main}`,
            outlineOffset: 2,
        },
        bgcolor: active ? alpha(theme.palette.primary.main, 0.12) : 'transparent',
        // فوق الأبيض الذهبي باهت نصّاً — العنبري الداكن يقرأ، والمرور يبقى بلون العلامة
        color: active ? (theme.palette.mode === 'light' ? theme.palette.primary.dark : theme.palette.primary.main) : 'inherit',
        '&:hover': {
            bgcolor: alpha(theme.palette.primary.main, 0.08),
        },
    });

    const drawer = (
        <Box
            component="nav"
            id="main-navigation"
            aria-label="القائمة الرئيسية"
            dir="rtl"
            sx={{ height: '100%', bgcolor: theme.palette.background.paper, overflowY: 'auto', overflowX: 'hidden' }}
        >
            {/* Keep desktop branding below the app bar; mobile gets its own close control. */}
            <Toolbar sx={{ justifyContent: 'flex-end' }}>
                {!isDesktop && (
                    <IconButton
                        onClick={handleDrawerClose}
                        aria-label="إغلاق القائمة الرئيسية"
                        disableRipple={reduceMotion}
                        sx={{ width: 44, height: 44 }}
                    >
                        <CloseIcon />
                    </IconButton>
                )}
            </Toolbar>
            <Toolbar sx={{ justifyContent: 'center', py: 3, flexDirection: 'column', gap: 0.5 }}>
                <BrandMark
                    sx={{
                        fontSize: { xs: '1.35rem', sm: '1.6rem' },
                        letterSpacing: '0.06em',
                    }}
                />
                <BrandTagline />
            </Toolbar>
            <List sx={{ px: 2, pb: 3 }}>
                {visibleMenu.map((entry) => {
                    if (entry.type === 'item') {
                        const active = isActive(entry.path);
                        return (
                            <ListItem key={entry.path} disablePadding sx={{ mb: 0.5 }}>
                                <ListItemButton
                                    component={RouterLink}
                                    to={entry.path}
                                    onClick={handleDrawerClose}
                                    aria-current={active ? 'page' : undefined}
                                    disableRipple={reduceMotion}
                                    sx={navButtonSx(active)}
                                >
                                    <ListItemIcon sx={{ color: 'inherit', minWidth: 40 }}>
                                        {entry.icon}
                                    </ListItemIcon>
                                    <ListItemText
                                        primary={entry.label}
                                        primaryTypographyProps={{ fontSize: '0.9rem', fontWeight: active ? 700 : 500 }}
                                    />
                                </ListItemButton>
                            </ListItem>
                        );
                    }

                    const { group } = entry;
                    const open = !!openGroups[group.key];
                    const groupActive = group.children.some((c) => isActive(c.path));

                    return (
                        <Box key={group.key} sx={{ mb: 0.5 }}>
                            <ListItem disablePadding>
                                <ListItemButton
                                    onClick={() => toggleGroup(group.key)}
                                    aria-expanded={open}
                                    aria-controls={`navigation-group-${group.key}`}
                                    disableRipple={reduceMotion}
                                    sx={{
                                        ...navButtonSx(false),
                                        bgcolor: groupActive
                                            ? alpha(theme.palette.primary.main, 0.06)
                                            : 'transparent',
                                        '&:hover': {
                                            bgcolor: alpha(theme.palette.primary.main, 0.08),
                                        },
                                    }}
                                >
                                    <ListItemIcon sx={{ color: groupActive ? (theme.palette.mode === 'light' ? theme.palette.primary.dark : theme.palette.primary.main) : 'inherit', minWidth: 40 }}>
                                        {group.icon}
                                    </ListItemIcon>
                                    <ListItemText
                                        primary={group.label}
                                        primaryTypographyProps={{
                                            fontSize: '0.95rem',
                                            fontWeight: 700,
                                        }}
                                    />
                                    {open ? <ExpandLess /> : <ExpandMore />}
                                </ListItemButton>
                            </ListItem>
                            <Collapse id={`navigation-group-${group.key}`} in={open} timeout={reduceMotion ? 0 : 'auto'} unmountOnExit>
                                <List component="div" disablePadding sx={{ paddingInlineStart: 1.5 }}>
                                    {group.children.map((child) => {
                                        const active = isActive(child.path);
                                        return (
                                            <ListItem key={child.path} disablePadding sx={{ mb: 0.25 }}>
                                                <ListItemButton
                                                    component={RouterLink}
                                                    to={child.path}
                                                    onClick={handleDrawerClose}
                                                    aria-current={active ? 'page' : undefined}
                                                    disableRipple={reduceMotion}
                                                    sx={{
                                                        ...navButtonSx(active),
                                                        py: 0.75,
                                                        paddingInlineStart: 1.5,
                                                    }}
                                                >
                                                    <ListItemIcon sx={{ color: 'inherit', minWidth: 36 }}>
                                                        {child.icon}
                                                    </ListItemIcon>
                                                    <ListItemText
                                                        primary={child.label}
                                                        primaryTypographyProps={{
                                                            fontSize: '0.85rem',
                                                            fontWeight: active ? 700 : 500,
                                                        }}
                                                    />
                                                </ListItemButton>
                                            </ListItem>
                                        );
                                    })}
                                </List>
                            </Collapse>
                        </Box>
                    );
                })}
            </List>
        </Box>
    );

    return (
        <Box dir="rtl" sx={{ display: 'flex', width: '100%', minHeight: '100vh' }}>
            <AppBar
                position="fixed"
                elevation={0}
                sx={{
                    zIndex: theme.zIndex.drawer + 1,
                    bgcolor: alpha(theme.palette.background.paper, 0.8),
                    backdropFilter: 'blur(12px)',
                    borderBottom: `1px solid ${alpha(theme.palette.divider, 0.5)}`,
                }}
            >
                <Toolbar>
                    <Tooltip title={drawerLabel}>
                        <IconButton
                            onClick={handleDrawerToggle}
                            aria-label={drawerLabel}
                            aria-controls="main-navigation"
                            aria-expanded={drawerOpen}
                            disableRipple={reduceMotion}
                            sx={{ marginInlineEnd: { xs: 0.5, sm: 2 }, width: 44, height: 44, flexShrink: 0 }}
                        >
                            {drawerOpen ? <CloseIcon /> : <MenuIcon />}
                        </IconButton>
                    </Tooltip>

                    {/* الاسم على سطح المكتب يسكن أعلى الدرج؛ تكراره في الشريط يزدحم */}
                    <BrandMark
                        sx={{
                            display: { xs: 'block', sm: 'none' },
                            cursor: 'pointer',
                            fontSize: '1.2rem',
                            letterSpacing: '0.06em',
                            minWidth: 0,
                            overflow: 'hidden',
                            textOverflow: 'ellipsis',
                        }}
                        onClick={() => navigate('/dashboard')}
                    />
                    <Box sx={{ flexGrow: 1 }} />

                    <Stack direction="row" spacing={1} sx={{ flexShrink: 0 }}>
                        <Tooltip title={isDarkMode ? 'الوضع الفاتح' : 'الوضع المظلم'}>
                            <IconButton onClick={toggleTheme}>
                                {isDarkMode ? <LightModeIcon /> : <DarkModeIcon />}
                            </IconButton>
                        </Tooltip>

                        <Tooltip title="الإشعارات">
                            <IconButton onClick={handleNotifOpen} aria-label={`الإشعارات (${unseenAlerts.length})`}>
                                <Badge badgeContent={unseenAlerts.length} color="error" showZero={false}>
                                    <NotificationsIcon />
                                </Badge>
                            </IconButton>
                        </Tooltip>

                        <Tooltip title="الحساب">
                            <IconButton onClick={handleMenuOpen}>
                                <Avatar sx={{ bgcolor: theme.palette.primary.main, width: 35, height: 35 }}>
                                    {user?.fullName?.charAt(0) || user?.username?.charAt(0) || 'U'}
                                </Avatar>
                            </IconButton>
                        </Tooltip>
                    </Stack>
                </Toolbar>
            </AppBar>

            <Menu
                anchorEl={anchorEl}
                open={Boolean(anchorEl)}
                onClose={handleMenuClose}
                transformOrigin={{ horizontal: 'left', vertical: 'top' }}
                anchorOrigin={{ horizontal: 'left', vertical: 'bottom' }}
                PaperProps={{ sx: { mt: 1, minWidth: 200, borderRadius: 3 } }}
            >
                <MenuItem>
                    <Box>
                        <Typography fontWeight="bold">{user?.fullName}</Typography>
                        <Typography variant="caption" color="textSecondary">
                            {user?.role}
                        </Typography>
                    </Box>
                </MenuItem>
                <Divider />
                {/* البابُ الثاني لكلِّ موظفٍ في حسابِه، فلا انتظارَ صلاحيةٍ ولا دورٍ:
                    المنفذُ يقرأُ صاحبَ الجلسةِ من التوكنِ وحدَه. */}
                <MenuItem
                    onClick={() => {
                        navigate('/security/2fa');
                        handleMenuClose();
                    }}
                >
                    <ListItemIcon>
                        <FingerprintIcon fontSize="small" />
                    </ListItemIcon>
                    التوثيقُ الخطويّ
                </MenuItem>
                <MenuItem
                    onClick={() => {
                        navigate('/settings');
                        handleMenuClose();
                    }}
                >
                    <ListItemIcon>
                        <SettingsIcon fontSize="small" />
                    </ListItemIcon>
                    الإعدادات
                </MenuItem>
                <MenuItem onClick={handleLogout} sx={{ color: 'error.main' }}>
                    <ListItemIcon>
                        <LogoutIcon fontSize="small" sx={{ color: 'error.main' }} />
                    </ListItemIcon>
                    تسجيل الخروج
                </MenuItem>
            </Menu>

            <Menu
                anchorEl={notifAnchor}
                open={Boolean(notifAnchor)}
                onClose={handleNotifClose}
                anchorOrigin={{ horizontal: 'left', vertical: 'bottom' }}
                transformOrigin={{ horizontal: 'left', vertical: 'top' }}
                PaperProps={{ sx: { width: 340, maxHeight: 420, borderRadius: 3 } }}
            >
                <Box p={2} display="flex" alignItems="center" justifyContent="space-between" gap={1}>
                    <Typography variant="subtitle2" fontWeight={800}>الإشعارات</Typography>
                    {unseenAlerts.length > 0 && (
                        <Button size="small" onClick={markAllAlertsRead}>تعليم الكل كمقروء</Button>
                    )}
                </Box>
                <Divider />
                {alerts.length === 0 ? (
                    <Box p={3} textAlign="center">
                        <Typography variant="body2" color="text.secondary">
                            لا توجد إشعارات حالياً
                        </Typography>
                    </Box>
                ) : (
                    alerts.map((alert) => {
                        const tone = ALERT_TONE[alert.type] || ALERT_TONE.info;
                        const AlertIcon = tone.Icon;
                        const isRead = readIds.includes(alert.id);
                        return (
                            <MenuItem key={alert.id} onClick={() => openAlert(alert)} sx={{ whiteSpace: 'normal', py: 1.25 }}>
                                <ListItemIcon sx={{ minWidth: 36, color: (t) => t.palette[tone.color].main }}>
                                    <AlertIcon fontSize="small" />
                                </ListItemIcon>
                                <Box>
                                    <Typography variant="body2" fontWeight={700} sx={{ opacity: isRead ? 0.55 : 1 }}>
                                        {alert.title}
                                        {alert.count ? ` (${alert.count})` : ''}
                                    </Typography>
                                    <Typography variant="caption" color="text.secondary" display="block">
                                        {alert.message}
                                    </Typography>
                                    <Typography variant="caption" color="text.secondary">
                                        {alert.time}
                                    </Typography>
                                </Box>
                            </MenuItem>
                        );
                    })
                )}
            </Menu>

            <Box
                sx={{
                    width: isDesktop && desktopOpen ? drawerWidth : 0,
                    flexShrink: 0,
                    transition: theme.transitions.create('width', {
                        duration: drawerDuration,
                        easing: theme.transitions.easing.easeInOut,
                    }),
                }}
            >
                <Drawer
                    anchor="right"
                    variant={isDesktop ? 'persistent' : 'temporary'}
                    open={drawerOpen}
                    onClose={handleDrawerClose}
                    transitionDuration={drawerDuration}
                    // MUI reverses Slide under RTL, so physical right-side motion must be explicit.
                    SlideProps={{ direction: 'left', easing: theme.transitions.easing.easeInOut }}
                    PaperProps={{
                        dir: 'rtl',
                        role: isDesktop ? undefined : 'dialog',
                        'aria-modal': isDesktop ? undefined : true,
                        'aria-label': 'القائمة الرئيسية',
                        style: { right: 0, left: 'auto' },
                    }}
                    ModalProps={{ keepMounted: true }}
                    sx={{
                        zIndex: isDesktop ? theme.zIndex.drawer : theme.zIndex.drawer + 2,
                        '& .MuiDrawer-paper': {
                            width: drawerWidth,
                            maxWidth: { xs: 'calc(100vw - 32px)', sm: '100%' },
                            boxSizing: 'border-box',
                            border: 'none',
                            borderInlineEnd: `1px solid ${theme.palette.divider}`,
                            bgcolor: theme.palette.background.paper,
                        },
                    }}
                >
                    {drawer}
                </Drawer>
            </Box>

            <Box
                component="main"
                sx={{
                    flex: '1 1 0%',
                    minWidth: 0,
                    p: { xs: 2, sm: 3 },
                    overflowX: 'auto',
                    bgcolor: theme.palette.background.default,
                    minHeight: '100vh',
                }}
            >
                <Toolbar />
                {permissionsUnknown && (
                    // قائمةٌ فارغةٌ لأنَّ الخادمَ تعذَّرَ ليستْ قائمةً فارغةً لأنَّ الدورَ صغيرٌ:
                    // بلا هذهِ الإشارةِ يمشي الموظفُ إلى مديرِهِ يشكو «حُذِفَتْ صلاحياتي».
                    <Alert severity="warning" sx={{ mb: 2, direction: 'rtl' }}>
                        لم تُقرأ صلاحياتك من الخادم، فقد لا تظهر بعض القوائم رغم أن حسابك يسمح بها.
                        المشكلة في الخدمة لا في دورك — أعد المحاولة بعد قليل أو أبلغ المدير.
                    </Alert>
                )}
                {unreadLists.length > 0 && (
                    // الفراغُ الذي سببُهُ طلبٌ ساقطٌ يُنتجُ قراراً خاطئاً: إضافةُ صندوقٍ
                    // «جديدٍ» تكراراً، أو تحويلُ طلبٍ بلا صندوقٍ، أو فرعٌ ثانٍ باسمٍ ثانٍ.
                    // الشاشةُ لا تملكُ أن تُصلحَ الطلبَ، لكنَّها تملكُ أن تُسمِّيَ ما لم تصلْ.
                    <Alert severity="warning" sx={{ mb: 2, direction: 'rtl' }} onClose={clearUnreadLists}>
                        لم تصلْ قوائم مساندة من الخادم: {unreadListsText(unreadLists)}.
                        فراغُها عدمُ وصولٍ لا عدمُ وجودٍ — لا تُضِفْ بديلاً ولا تُغيِّرْ قيمةً اعتماداً عليها، وأعدْ فتح الشاشة.
                    </Alert>
                )}
                <Snackbar
                    open={!!alertMarkFail}
                    anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}
                    onClose={() => setAlertMarkFail('')}
                    message={alertMarkFail}
                    autoHideDuration={9000}
                >
                    <Alert severity="warning" variant="filled" onClose={() => setAlertMarkFail('')}
                        sx={{ direction: 'rtl', maxWidth: 560 }}>
                        {alertMarkFail}
                    </Alert>
                </Snackbar>
                <ConfirmProvider>
                    <PageErrorBoundary key={location.pathname}>
                        <Outlet />
                    </PageErrorBoundary>
                </ConfirmProvider>
            </Box>
        </Box>
    );
}
