import { useState, useEffect } from 'react';
import {
    Box, Typography, Paper, Table, TableBody, TableCell, TableContainer,
    TableHead, TableRow, Button, Dialog, DialogTitle, DialogContent,
    DialogActions, TextField, Grid, Alert, IconButton, Chip, CircularProgress,
    MenuItem, FormControl, InputLabel, Select, Stack, Divider,
} from '@mui/material';
import { Add as AddIcon, Visibility as VisibilityIcon, Send as SendIcon } from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';

interface Ticket {
    id: number;
    clientId: number;
    clientName?: string;
    assignedTo?: number | null;
    assignedToName?: string;
    title: string;
    description: string;
    status: string;
    priority: string;
    category: string;
    createdAt: string;
    resolvedAt?: string | null;
}

interface TicketReply {
    id: number;
    message: string;
    isClient: boolean;
    authorName?: string;
    createdAt: string;
}

interface TicketDetail {
    id: number;
    clientId: number;
    clientName?: string;
    title: string;
    description: string;
    status: string;
    priority: string;
    category: string;
    assignedTo?: number | null;
    assignedToName?: string;
    resolution?: string | null;
    createdAt: string;
    resolvedAt?: string | null;
    replies: TicketReply[];
}

interface Client {
    id: number;
    fullName: string;
}

const STATUS: Record<string, { label: string; tone: 'info' | 'warning' | 'success' | 'default' }> = {
    Open: { label: 'مفتوحة', tone: 'info' },
    InProgress: { label: 'قيد المعالجة', tone: 'warning' },
    Resolved: { label: 'محلولة', tone: 'success' },
    Closed: { label: 'مغلقة', tone: 'default' },
};

const PRIORITY: Record<string, { label: string; tone: 'default' | 'info' | 'warning' | 'error' }> = {
    Low: { label: 'منخفضة', tone: 'default' },
    Medium: { label: 'متوسطة', tone: 'info' },
    High: { label: 'عالية', tone: 'warning' },
    Urgent: { label: 'عاجلة', tone: 'error' },
};

const CATEGORY: Record<string, string> = {
    Technical: 'تقني',
    Billing: 'فوترة',
    General: 'عام',
    Other: 'أخرى',
};

const statusLabel = (s: string) => STATUS[s]?.label || s;
const clientLabel = (t?: Ticket) => t?.clientName || '—';
const emptyForm = { clientId: '' as number | '', title: '', description: '', priority: 'Medium', category: 'General' };

export default function Tickets() {
    const [tickets, setTickets] = useState<Ticket[]>([]);
    const [clients, setClients] = useState<Client[]>([]);
    const [createOpen, setCreateOpen] = useState<boolean>(false);
    const [error, setError] = useState<string>('');
    const [success, setSuccess] = useState<string>('');
    const [statusFilter, setStatusFilter] = useState<string>('all');
    const [loading, setLoading] = useState(true);
    const [saving, setSaving] = useState(false);
    const [viewing, setViewing] = useState<Ticket | null>(null);
    const [detail, setDetail] = useState<TicketDetail | null>(null);
    const [detailLoading, setDetailLoading] = useState(false);
    const [replyText, setReplyText] = useState('');
    const [nextStatus, setNextStatus] = useState<string>('');
    const [formData, setFormData] = useState(emptyForm);
    const { user, isAdmin } = useAuth();

    const canManage = isAdmin || ['admin', 'support'].includes((user?.role || '').toLowerCase());

    useEffect(() => {
        fetchTickets();
    }, [statusFilter]);

    useEffect(() => {
        fetchClients();
    }, []);

    const fetchTickets = async () => {
        setLoading(true);
        try {
            const params: any = {};
            if (statusFilter !== 'all') params.status = statusFilter;
            const response = await api.get('/tickets', { params });
            const list = response.data?.data ?? [];
            if (response.data.success) setTickets(Array.isArray(list) ? list : []);
        } catch (err: any) {
            setError(err?.response?.data?.message || 'تعذّر تحميل التذاكر');
        } finally {
            setLoading(false);
        }
    };

    const fetchClients = async () => {
        try {
            // /clients/options يعيد كل الدفتر بلا ترقيم. طلب /clients بصفحة من 500
            // كان يردّ 200 فقط (سقف الخادم)، فيغيب عن الموظف كل عميل بعد المئتَين.
            const response = await api.get('/clients/options');
            const list = response.data?.data ?? [];
            setClients(Array.isArray(list) ? list : []);
        } catch (err: any) {
            setError(err?.response?.data?.message || 'تعذّر تحميل العملاء');
        }
    };

    const handleCreateTicket = async () => {
        setSaving(true);
        try {
            await api.post('/tickets', { ...formData, clientId: Number(formData.clientId) });
            setSuccess('تم إنشاء التذكرة بنجاح');
            setCreateOpen(false);
            setFormData(emptyForm);
            fetchTickets();
            setTimeout(() => setSuccess(''), 3000);
        } catch (err: any) {
            setError(err?.response?.data?.message || 'حدث خطأ أثناء إنشاء التذكرة');
        } finally {
            setSaving(false);
        }
    };

    const openTicket = async (ticket: Ticket) => {
        setViewing(ticket);
        setNextStatus(ticket.status);
        setDetail(null);
        setReplyText('');
        setDetailLoading(true);
        try {
            const response = await api.get(`/tickets/${ticket.id}`);
            setDetail(response.data?.data ?? null);
        } catch (err: any) {
            setError(err?.response?.data?.message || 'تعذّر تحميل تفاصيل التذكرة');
        } finally {
            setDetailLoading(false);
        }
    };

    const closeView = () => {
        setViewing(null);
        setDetail(null);
        setReplyText('');
    };

    const handleSendReply = async () => {
        if (!viewing || !replyText.trim()) return;
        setSaving(true);
        try {
            await api.post(`/tickets/${viewing.id}/reply`, { message: replyText.trim() });
            const response = await api.get(`/tickets/${viewing.id}`);
            setDetail(response.data?.data ?? null);
            setNextStatus(response.data?.data?.status || 'InProgress');
            setTickets((prev) => prev.map((t) =>
                (t.id === viewing.id ? { ...t, status: response.data?.data?.status || 'InProgress' } : t)));
            setReplyText('');
        } catch (err: any) {
            setError(err?.response?.data?.message || 'تعذّر إرسال الرد');
        } finally {
            setSaving(false);
        }
    };

    const handleStatusChange = async () => {
        if (!viewing) return;
        setSaving(true);
        try {
            await api.put(`/tickets/${viewing.id}/status`, { status: nextStatus });
            setTickets((prev) => prev.map((t) => (t.id === viewing.id ? { ...t, status: nextStatus } : t)));
            closeView();
            setSuccess('تم تحديث حالة التذكرة');
            setTimeout(() => setSuccess(''), 3000);
        } catch (err: any) {
            setError(err?.response?.data?.message || 'تعذّر تحديث حالة التذكرة');
        } finally {
            setSaving(false);
        }
    };

    return (
        <Box>
            <Stack direction="row" spacing={2} alignItems="center" sx={{ mb: 3, flexWrap: 'wrap', gap: 1.5 }}>
                <Box>
                    <Typography variant="h4" sx={{ fontWeight: 700 }}>تذاكر الدعم</Typography>
                    <Typography variant="body2" color="text.secondary">
                        بلاغات المشتركين، من فتح التذكرة حتى إغلاقها.
                    </Typography>
                </Box>
                <Box sx={{ flexGrow: 1 }} />
                <FormControl size="small" sx={{ minWidth: 170 }}>
                    <InputLabel>الحالة</InputLabel>
                    <Select label="الحالة" value={statusFilter}
                        onChange={(e) => setStatusFilter(e.target.value as string)}>
                        <MenuItem value="all">كل الحالات</MenuItem>
                        {Object.entries(STATUS).map(([value, meta]) => (
                            <MenuItem key={value} value={value}>{meta.label}</MenuItem>
                        ))}
                    </Select>
                </FormControl>
                <Button variant="contained" startIcon={<AddIcon />} onClick={() => setCreateOpen(true)}>
                    تذكرة جديدة
                </Button>
            </Stack>

            {success && <Alert severity="success" sx={{ mb: 2 }}>{success}</Alert>}
            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <TableContainer component={Paper}>
                <Table>
                    <TableHead>
                        <TableRow>
                            <TableCell width={56}>#</TableCell>
                            <TableCell>العنوان</TableCell>
                            <TableCell>العميل</TableCell>
                            <TableCell width={140}>الحالة</TableCell>
                            <TableCell width={120}>الأولوية</TableCell>
                            <TableCell width={180}>التاريخ</TableCell>
                            <TableCell width={72} align="center">الإجراءات</TableCell>
                        </TableRow>
                    </TableHead>
                    <TableBody>
                        {loading ? (
                            <TableRow>
                                <TableCell colSpan={7} align="center"><CircularProgress size={22} /></TableCell>
                            </TableRow>
                        ) : tickets.length === 0 ? (
                            <TableRow>
                                <TableCell colSpan={7} align="center" sx={{ py: 5, color: 'text.secondary' }}>
                                    لا توجد تذاكر{statusFilter !== 'all' ? ` بحالة ${statusLabel(statusFilter)}` : ''}
                                </TableCell>
                            </TableRow>
                        ) : tickets.map((ticket, idx) => (
                            <TableRow key={ticket.id} hover>
                                <TableCell>{idx + 1}</TableCell>
                                <TableCell sx={{ fontWeight: 600 }}>{ticket.title}</TableCell>
                                <TableCell>{clientLabel(ticket)}</TableCell>
                                <TableCell>
                                    <Chip size="small" label={statusLabel(ticket.status)}
                                        color={STATUS[ticket.status]?.tone || 'default'} />
                                </TableCell>
                                <TableCell>
                                    <Chip size="small" variant="outlined"
                                        label={PRIORITY[ticket.priority]?.label || ticket.priority}
                                        color={PRIORITY[ticket.priority]?.tone || 'default'} />
                                </TableCell>
                                <TableCell sx={{ fontVariantNumeric: 'tabular-nums' }}>
                                    {ticket.createdAt ? new Date(ticket.createdAt).toLocaleString('ar-SY') : '—'}
                                </TableCell>
                                <TableCell align="center">
                                    <IconButton size="small" onClick={() => openTicket(ticket)} aria-label="عرض التذكرة">
                                        <VisibilityIcon fontSize="small" />
                                    </IconButton>
                                </TableCell>
                            </TableRow>
                        ))}
                    </TableBody>
                </Table>
            </TableContainer>

            {/* عرض التذكرة وتغيير حالتها */}
            <Dialog open={!!viewing} onClose={closeView} maxWidth="md" fullWidth>
                <DialogTitle sx={{ pb: 1 }}>
                    <Stack direction="row" spacing={1.5} alignItems="center" sx={{ flexWrap: 'wrap', gap: 1.5 }}>
                        <Typography variant="h6" component="span" fontWeight={800}>{viewing?.title}</Typography>
                        {viewing && (
                            <Chip size="small" label={statusLabel(viewing.status)}
                                color={STATUS[viewing.status]?.tone || 'default'} />
                        )}
                    </Stack>
                </DialogTitle>
                <DialogContent>
                    {error && (
                        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                            {error}
                        </Alert>
                    )}
                    <Grid container spacing={2} sx={{ mt: 0.5 }}>
                        <Grid item xs={12} sm={4}>
                            <Typography variant="caption" color="text.secondary">العميل</Typography>
                            <Typography variant="body2" fontWeight={600}>
                                {detail?.clientName || clientLabel(viewing || undefined)}
                            </Typography>
                        </Grid>
                        <Grid item xs={6} sm={4}>
                            <Typography variant="caption" color="text.secondary">الأولوية</Typography>
                            <Typography variant="body2">
                                {viewing ? (PRIORITY[viewing.priority]?.label || viewing.priority) : ''}
                            </Typography>
                        </Grid>
                        <Grid item xs={6} sm={4}>
                            <Typography variant="caption" color="text.secondary">التصنيف</Typography>
                            <Typography variant="body2">
                                {viewing ? (CATEGORY[viewing.category] || viewing.category || '—') : ''}
                            </Typography>
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <Typography variant="caption" color="text.secondary">المسؤول</Typography>
                            <Typography variant="body2">{detail?.assignedToName || 'غير معيَّن'}</Typography>
                        </Grid>
                        <Grid item xs={12} sm={8}>
                            <Typography variant="caption" color="text.secondary">تاريخ الفتح</Typography>
                            <Typography variant="body2" sx={{ fontVariantNumeric: 'tabular-nums' }}>
                                {viewing?.createdAt ? new Date(viewing.createdAt).toLocaleString('ar-SY') : '—'}
                            </Typography>
                        </Grid>
                        <Grid item xs={12}>
                            <Typography variant="caption" color="text.secondary">الوصف</Typography>
                            <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap', mt: 0.5 }}>
                                {viewing?.description?.trim() || 'لا يوجد وصف.'}
                            </Typography>
                        </Grid>

                        <Grid item xs={12}>
                            <Divider sx={{ my: 0.5 }} />
                            <Stack direction="row" spacing={1} alignItems="center" sx={{ mt: 1.5 }}>
                                <Typography variant="subtitle2">الردود</Typography>
                                <Chip size="small" variant="outlined" label={detail?.replies?.length ?? 0} />
                            </Stack>
                        </Grid>

                        {detailLoading ? (
                            <Grid item xs={12}>
                                <Box display="flex" justifyContent="center" py={2}>
                                    <CircularProgress size={22} />
                                </Box>
                            </Grid>
                        ) : (detail?.replies?.length ?? 0) === 0 ? (
                            <Grid item xs={12}>
                                <Typography variant="body2" color="text.secondary">
                                    لا توجد ردود بعد على هذه التذكرة.
                                </Typography>
                            </Grid>
                        ) : (
                            <Grid item xs={12}>
                                <Stack spacing={1.25}>
                                    {detail?.replies.map((reply) => (
                                        <Paper key={reply.id} variant="outlined" sx={{ p: 1.5 }}>
                                            <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 0.5 }}>
                                                <Chip
                                                    size="small"
                                                    label={reply.isClient ? 'العميل' : (reply.authorName || 'الدعم')}
                                                    color={reply.isClient ? 'info' : 'default'}
                                                    variant={reply.isClient ? 'filled' : 'outlined'}
                                                />
                                                <Typography variant="caption" color="text.secondary"
                                                    sx={{ fontVariantNumeric: 'tabular-nums' }}>
                                                    {reply.createdAt ? new Date(reply.createdAt).toLocaleString('ar-SY') : ''}
                                                </Typography>
                                            </Stack>
                                            <Typography variant="body2" sx={{ whiteSpace: 'pre-wrap' }}>
                                                {reply.message}
                                            </Typography>
                                        </Paper>
                                    ))}
                                </Stack>
                            </Grid>
                        )}

                        <Grid item xs={12}>
                            <TextField
                                fullWidth
                                size="small"
                                multiline
                                minRows={2}
                                maxRows={5}
                                label="رد جديد"
                                placeholder="اكتب ردك على التذكرة…"
                                value={replyText}
                                onChange={(e) => setReplyText(e.target.value)}
                            />
                        </Grid>

                        {canManage && (
                            <Grid item xs={12} sm={6}>
                                <FormControl fullWidth size="small">
                                    <InputLabel>تغيير الحالة</InputLabel>
                                    <Select label="تغيير الحالة" value={nextStatus}
                                        onChange={(e) => setNextStatus(e.target.value as string)}>
                                        {Object.entries(STATUS).map(([value, meta]) => (
                                            <MenuItem key={value} value={value}>{meta.label}</MenuItem>
                                        ))}
                                    </Select>
                                </FormControl>
                            </Grid>
                        )}
                    </Grid>
                </DialogContent>
                <DialogActions sx={{ px: 3, pb: 2 }}>
                    <Button onClick={closeView}>إغلاق</Button>
                    <Button onClick={handleSendReply} variant="outlined" startIcon={<SendIcon />}
                        disabled={saving || !replyText.trim()}>
                        إرسال الرد
                    </Button>
                    {canManage && (
                        <Button onClick={handleStatusChange} variant="contained"
                            disabled={saving || nextStatus === (detail?.status || viewing?.status)}>
                            {saving && <CircularProgress size={16} sx={{ ml: 1 }} />}
                            حفظ الحالة
                        </Button>
                    )}
                </DialogActions>
            </Dialog>

            {/* تذكرة جديدة */}
            <Dialog open={createOpen} onClose={() => setCreateOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>تذكرة جديدة</DialogTitle>
                <DialogContent>
                    {error && (
                        <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>
                            {error}
                        </Alert>
                    )}
                    <Grid container spacing={2} sx={{ mt: 0.5 }}>
                        <Grid item xs={12}>
                            <FormControl fullWidth>
                                <InputLabel>اختر العميل</InputLabel>
                                <Select
                                    value={formData.clientId}
                                    onChange={(e) => setFormData({ ...formData, clientId: e.target.value as number })}
                                    label="اختر العميل"
                                >
                                    {clients.length === 0 && <MenuItem value="" disabled>لا يوجد عملاء</MenuItem>}
                                    {clients.map((client) => (
                                        <MenuItem key={client.id} value={client.id}>
                                            {client.fullName}
                                        </MenuItem>
                                    ))}
                                </Select>
                            </FormControl>
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth label="العنوان" value={formData.title}
                                onChange={(e) => setFormData({ ...formData, title: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth label="الوصف" multiline rows={4} value={formData.description}
                                onChange={(e) => setFormData({ ...formData, description: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <FormControl fullWidth>
                                <InputLabel>الأولوية</InputLabel>
                                <Select label="الأولوية" value={formData.priority}
                                    onChange={(e) => setFormData({ ...formData, priority: e.target.value as string })}>
                                    {Object.entries(PRIORITY).map(([value, meta]) => (
                                        <MenuItem key={value} value={value}>{meta.label}</MenuItem>
                                    ))}
                                </Select>
                            </FormControl>
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <FormControl fullWidth>
                                <InputLabel>التصنيف</InputLabel>
                                <Select label="التصنيف" value={formData.category}
                                    onChange={(e) => setFormData({ ...formData, category: e.target.value as string })}>
                                    {Object.entries(CATEGORY).map(([value, label]) => (
                                        <MenuItem key={value} value={value}>{label}</MenuItem>
                                    ))}
                                </Select>
                            </FormControl>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setCreateOpen(false)}>إلغاء</Button>
                    <Button onClick={handleCreateTicket} variant="contained"
                        disabled={saving || !formData.clientId || !formData.title.trim()}>
                        {saving && <CircularProgress size={16} sx={{ ml: 1 }} />}
                        إنشاء
                    </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}
