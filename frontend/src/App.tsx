import { BrowserRouter as Router, Routes, Route, Navigate } from 'react-router-dom';
import { lazy, Suspense, useState, useEffect, useMemo } from 'react';
import { ThemeProvider, CssBaseline, GlobalStyles, Box, CircularProgress, Typography } from '@mui/material';
import { lightTheme, darkTheme } from './theme/theme';
import { globalStyles } from './theme/globalStyles';
import { AuthProvider, useAuth } from './context/AuthContext';
import Layout from './components/Layout';
import Login from './pages/Login';
import PrivateRoute from './components/PrivateRoute';
import PageErrorBoundary from './components/PageErrorBoundary';
import { ThemeContext } from './context/ThemeContext';

// Lazy loading
const Dashboard = lazy(() => import('./pages/Dashboard'));
const Clients = lazy(() => import('./pages/Clients'));
const ClientDuplicates = lazy(() => import('./pages/ClientDuplicates'));
const ClientForm = lazy(() => import('./pages/ClientForm'));
const Users = lazy(() => import('./pages/Users'));
const Financial = lazy(() => import('./pages/Financial'));
const Plans = lazy(() => import('./pages/Plans'));
const Inventory = lazy(() => import('./pages/Inventory'));
const Purchases = lazy(() => import('./pages/Purchases'));
const Sales = lazy(() => import('./pages/Sales'));
const Invoices = lazy(() => import('./pages/Invoices'));
const Tickets = lazy(() => import('./pages/Tickets'));
const Requests = lazy(() => import('./pages/Requests'));
const ClientPortal = lazy(() => import('./pages/ClientPortal'));
const Activate = lazy(() => import('./pages/Activate'));
const Reports = lazy(() => import('./pages/Reports'));
const Analytics = lazy(() => import('./pages/Analytics'));
const Settings = lazy(() => import('./pages/Settings'));
const TwoFactorSetup = lazy(() => import('./pages/TwoFactorSetup'));
const MikroTikDevices = lazy(() => import('./pages/MikroTikDevices'));
const RadiusNas = lazy(() => import('./pages/RadiusNas'));
const Secrets = lazy(() => import('./pages/Secrets'));
const MikroTikDiscovery = lazy(() => import('./pages/MikroTikDiscovery'));
const Accounts = lazy(() => import('./pages/Accounts'));
const CashBoxes = lazy(() => import('./pages/CashBoxes'));
const Settlements = lazy(() => import('./pages/Settlements'));
const Materials = lazy(() => import('./pages/Materials'));
const PurchaseInvoices = lazy(() => import('./pages/PurchaseInvoices'));
const SalesInvoices = lazy(() => import('./pages/SalesInvoices'));
const CashFlow = lazy(() => import('./pages/CashFlow'));
const Receivables = lazy(() => import('./pages/Receivables'));
const Topology = lazy(() => import('./pages/Topology'));
const Towers = lazy(() => import('./pages/Towers'));
const PtpLinks = lazy(() => import('./pages/PtpLinks'));
const DistributionPoints = lazy(() => import('./pages/DistributionPoints'));
const RadioDevices = lazy(() => import('./pages/RadioDevices'));
const RadioHistory = lazy(() => import('./pages/RadioHistory'));
const RadioAlerts = lazy(() => import('./pages/RadioAlerts'));
const RadioFirmware = lazy(() => import('./pages/RadioFirmware'));
const RadioImpact = lazy(() => import('./pages/RadioImpact'));
const NetworkTraffic = lazy(() => import('./pages/NetworkTraffic'));
const TowerMap = lazy(() => import('./pages/TowerMap'));
const RadiusSessions = lazy(() => import('./pages/RadiusSessions'));
const IpPools = lazy(() => import('./pages/IpPools'));
const OpsBoard = lazy(() => import('./pages/OpsBoard'));
const TaskBoard = lazy(() => import('./pages/TaskBoard'));
const Resellers = lazy(() => import('./pages/Resellers'));
const Subscriber360 = lazy(() => import('./pages/Subscriber360'));
const AuditTrail = lazy(() => import('./pages/AuditTrail'));
const AuthLog = lazy(() => import('./pages/AuthLog'));
const Messages = lazy(() => import('./pages/Messages'));
const Journal = lazy(() => import('./pages/Journal'));
const LedgerReports = lazy(() => import('./pages/LedgerReports'));
const LedgerImport = lazy(() => import('./pages/LedgerImport'));
const SubscriberImport = lazy(() => import('./pages/SubscriberImport'));
const HrEmployees = lazy(() => import('./pages/HrEmployees'));
const HrAttendance = lazy(() => import('./pages/HrAttendance'));
const HrPayroll = lazy(() => import('./pages/HrPayroll'));
const HrDevices = lazy(() => import('./pages/HrDevices'));
const HrLeaves = lazy(() => import('./pages/HrLeaves'));
const HrDepartments = lazy(() => import('./pages/HrDepartments'));
const Quotations = lazy(() => import('./pages/Quotations'));
const Branches = lazy(() => import('./pages/Branches'));
const Warehouses = lazy(() => import('./pages/Warehouses'));
const StockBoard = lazy(() => import('./pages/StockBoard'));
const StockMovements = lazy(() => import('./pages/StockMovements'));
const StockReconciliation = lazy(() => import('./pages/StockReconciliation'));
// أصناف Tailwind هنا ميتة (لا @tailwind في أي ملف CSS)، فالحلّاف كان يظهر شاشة فارغة
const LoadingFallback = () => (
    <Box height="100vh" display="flex" flexDirection="column" alignItems="center" justifyContent="center" gap={2}>
        <CircularProgress size={38} thickness={4} />
        <Typography variant="caption" color="text.secondary">
            جارٍ التحميل…
        </Typography>
    </Box>
);

function RadioReadRoute({ children }: { children: React.ReactNode }) {
    const { isAdmin, hasPermission } = useAuth();
    if (!isAdmin && !hasPermission('radio.view')) return <Typography role="alert">لا تملك صلاحية قراءة أجهزة الراديو</Typography>;
    return <Suspense fallback={<LoadingFallback />}>{children}</Suspense>;
}

function App() {
    const [isDarkMode, setIsDarkMode] = useState(() => {
        const saved = localStorage.getItem('theme');
        // العلامة مصمّمة على أسود، فمن بلا اختيار محفوظ يفتح على الداكن
        return saved !== 'light';
    });

    useEffect(() => {
        localStorage.setItem('theme', isDarkMode ? 'dark' : 'light');
    }, [isDarkMode]);

    const theme = useMemo(() => (isDarkMode ? darkTheme : lightTheme), [isDarkMode]);
    const toggleTheme = () => setIsDarkMode(!isDarkMode);

    return (
        <ThemeContext.Provider value={{ isDarkMode, toggleTheme }}>
            <ThemeProvider theme={theme}>
                <CssBaseline />
                <GlobalStyles styles={globalStyles(theme)} />
                <AuthProvider>
                    <Router>
                        <Routes>
                            <Route path="/login" element={<Login />} />

                            {/* الرابط للعامة: من يفتحه لم يدخل بعد، والتوكن نفسه هو الدليل.
                                لا هيكل الإدارة هنا، فالحاجز ضدّ العطب لازم وإلا بيّضت
                                صفحةٌ مكسورة الرابطَ كلّه أمام زبونٍ لا يملك ما يعيد به. */}
                            <Route path="/activate" element={<PageErrorBoundary><Suspense fallback={<LoadingFallback />}><Activate /></Suspense></PageErrorBoundary>} />

                            {/* البوابة خارج هيكل الإدارة: القائمة الجانبية تجلب نقاط
                                محصورة بالموظفين، فأي طلب منها يطرد العميل بـ 401. */}
                            <Route path="/portal" element={<PrivateRoute scope="client"><PageErrorBoundary><Suspense fallback={<LoadingFallback />}><ClientPortal /></Suspense></PageErrorBoundary></PrivateRoute>} />
                            <Route path="/client-portal" element={<Navigate to="/portal" replace />} />

                            <Route path="/" element={<PrivateRoute scope="staff"><Layout /></PrivateRoute>}>
                                <Route index element={<Navigate to="/dashboard" replace />} />
                                <Route path="dashboard" element={<Suspense fallback={<LoadingFallback />}><Dashboard /></Suspense>} />
                                <Route path="ops" element={<Suspense fallback={<LoadingFallback />}><OpsBoard /></Suspense>} />
                                <Route path="tasks" element={<Suspense fallback={<LoadingFallback />}><TaskBoard /></Suspense>} />
                                <Route path="clients" element={<Suspense fallback={<LoadingFallback />}><Clients /></Suspense>} />
                                <Route path="clients/new" element={<Suspense fallback={<LoadingFallback />}><ClientForm /></Suspense>} />
                                <Route path="clients/edit/:id" element={<Suspense fallback={<LoadingFallback />}><ClientForm /></Suspense>} />
                                <Route path="clients/duplicates" element={<Suspense fallback={<LoadingFallback />}><ClientDuplicates /></Suspense>} />
                                <Route path="clients/:id/overview" element={<Suspense fallback={<LoadingFallback />}><Subscriber360 /></Suspense>} />
                                <Route path="topology" element={<Suspense fallback={<LoadingFallback />}><Topology /></Suspense>} />
                                <Route path="towers" element={<Suspense fallback={<LoadingFallback />}><Towers /></Suspense>} />
                                <Route path="ptp-links" element={<Suspense fallback={<LoadingFallback />}><PtpLinks /></Suspense>} />
                                <Route path="distribution-points" element={<Suspense fallback={<LoadingFallback />}><DistributionPoints /></Suspense>} />
                                <Route path="radios" element={<Suspense fallback={<LoadingFallback />}><RadioDevices /></Suspense>} />
                                <Route path="radios/history" element={<RadioReadRoute><RadioHistory /></RadioReadRoute>} />
                                <Route path="radios/alerts" element={<RadioReadRoute><RadioAlerts /></RadioReadRoute>} />
                                <Route path="radios/firmware" element={<RadioReadRoute><RadioFirmware /></RadioReadRoute>} />
                                <Route path="radios/impact" element={<RadioReadRoute><RadioImpact /></RadioReadRoute>} />
                                <Route path="network-traffic" element={<Suspense fallback={<LoadingFallback />}><NetworkTraffic /></Suspense>} />
                                <Route path="tower-map" element={<Suspense fallback={<LoadingFallback />}><TowerMap /></Suspense>} />
                                <Route path="analytics" element={<Suspense fallback={<LoadingFallback />}><Analytics /></Suspense>} />
                                <Route path="radius-sessions" element={<Suspense fallback={<LoadingFallback />}><RadiusSessions /></Suspense>} />
                                <Route path="ip-pools" element={<Suspense fallback={<LoadingFallback />}><IpPools /></Suspense>} />
                                <Route path="resellers" element={<Suspense fallback={<LoadingFallback />}><Resellers /></Suspense>} />
                                <Route path="branches" element={<Suspense fallback={<LoadingFallback />}><Branches /></Suspense>} />
                                <Route path="users" element={<Suspense fallback={<LoadingFallback />}><Users /></Suspense>} />
                                <Route path="financial" element={<Suspense fallback={<LoadingFallback />}><Financial /></Suspense>} />
                                <Route path="plans" element={<Suspense fallback={<LoadingFallback />}><Plans /></Suspense>} />
                                <Route path="inventory" element={<Suspense fallback={<LoadingFallback />}><Inventory /></Suspense>} />
                                <Route path="warehouses" element={<Suspense fallback={<LoadingFallback />}><Warehouses /></Suspense>} />
                                <Route path="stock" element={<Suspense fallback={<LoadingFallback />}><StockBoard /></Suspense>} />
                                <Route path="stock-movements" element={<Suspense fallback={<LoadingFallback />}><StockMovements /></Suspense>} />
                                <Route path="stock-reconciliation" element={<Suspense fallback={<LoadingFallback />}><StockReconciliation /></Suspense>} />
                                <Route path="purchases" element={<Suspense fallback={<LoadingFallback />}><Purchases /></Suspense>} />
                                <Route path="sales" element={<Suspense fallback={<LoadingFallback />}><Sales /></Suspense>} />
                                <Route path="invoices" element={<Suspense fallback={<LoadingFallback />}><Invoices /></Suspense>} />
                                <Route path="tickets" element={<Suspense fallback={<LoadingFallback />}><Tickets /></Suspense>} />
                                <Route path="client-requests" element={<Suspense fallback={<LoadingFallback />}><Requests /></Suspense>} />
                                <Route path="reports" element={<Suspense fallback={<LoadingFallback />}><Reports /></Suspense>} />
                                <Route path="settings" element={<Suspense fallback={<LoadingFallback />}><Settings /></Suspense>} />
                                {/* البابُ الثاني يخصُّ صاحبَ الجلسةِ وحدَه، فلا صلاحيةَ فيه تُسأل:
                                    كلُّ منفذٍ يقرأُ المستخدمَ من التوكنِ، فأيُّ موظفٍ يفتحُ حسابَه. */}
                                <Route path="security/2fa" element={<Suspense fallback={<LoadingFallback />}><TwoFactorSetup /></Suspense>} />
                                <Route path="mikrotik-devices" element={<Suspense fallback={<LoadingFallback />}><MikroTikDevices /></Suspense>} />
                                <Route path="radius-nas" element={<Suspense fallback={<LoadingFallback />}><RadiusNas /></Suspense>} />
                                <Route path="secrets" element={<Suspense fallback={<LoadingFallback />}><Secrets /></Suspense>} />
                                <Route path="mikrotik-discovery" element={<Suspense fallback={<LoadingFallback />}><MikroTikDiscovery /></Suspense>} />
                                <Route path="accounts" element={<Suspense fallback={<LoadingFallback />}><Accounts /></Suspense>} />
                                <Route path="cash-boxes" element={<Suspense fallback={<LoadingFallback />}><CashBoxes /></Suspense>} />
                                <Route path="settlements" element={<Suspense fallback={<LoadingFallback />}><Settlements /></Suspense>} />
                                <Route path="materials" element={<Suspense fallback={<LoadingFallback />}><Materials /></Suspense>} />
                                <Route path="purchase-invoices" element={<Suspense fallback={<LoadingFallback />}><PurchaseInvoices /></Suspense>} />
                                <Route path="sales-invoices" element={<Suspense fallback={<LoadingFallback />}><SalesInvoices /></Suspense>} />
                                <Route path="quotations" element={<Suspense fallback={<LoadingFallback />}><Quotations /></Suspense>} />
                                <Route path="cash-flow" element={<Suspense fallback={<LoadingFallback />}><CashFlow /></Suspense>} />
                                <Route path="receivables" element={<Suspense fallback={<LoadingFallback />}><Receivables /></Suspense>} />
                                <Route path="audit" element={<Suspense fallback={<LoadingFallback />}><AuditTrail /></Suspense>} />
                                <Route path="audit/auth" element={<Suspense fallback={<LoadingFallback />}><AuthLog /></Suspense>} />
                                <Route path="messages" element={<Suspense fallback={<LoadingFallback />}><Messages /></Suspense>} />
                                <Route path="journal" element={<Suspense fallback={<LoadingFallback />}><Journal /></Suspense>} />
                                <Route path="ledger-reports" element={<Suspense fallback={<LoadingFallback />}><LedgerReports /></Suspense>} />
                                <Route path="ledger-import" element={<Suspense fallback={<LoadingFallback />}><LedgerImport /></Suspense>} />
                                <Route path="subscriber-import" element={<Suspense fallback={<LoadingFallback />}><SubscriberImport /></Suspense>} />
                                <Route path="hr/employees" element={<Suspense fallback={<LoadingFallback />}><HrEmployees /></Suspense>} />
                                <Route path="hr/attendance" element={<Suspense fallback={<LoadingFallback />}><HrAttendance /></Suspense>} />
                                <Route path="hr/payroll" element={<Suspense fallback={<LoadingFallback />}><HrPayroll /></Suspense>} />
                                <Route path="hr/devices" element={<Suspense fallback={<LoadingFallback />}><HrDevices /></Suspense>} />
                                <Route path="hr/leaves" element={<Suspense fallback={<LoadingFallback />}><HrLeaves /></Suspense>} />
                                <Route path="hr/departments" element={<Suspense fallback={<LoadingFallback />}><HrDepartments /></Suspense>} />
                            </Route>
                        </Routes>
                    </Router>
                </AuthProvider>
            </ThemeProvider>
        </ThemeContext.Provider>
    );
}

export default App;