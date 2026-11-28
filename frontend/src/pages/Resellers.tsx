import { useCallback, useEffect, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
    DialogTitle, Divider, Drawer, FormControlLabel, Grid, IconButton, InputAdornment,
    MenuItem, Paper, Stack, Switch, Table, TableBody, TableCell, TableHead, TablePagination,
    TableRow, TextField, Tooltip, Typography,
} from '@mui/material';
import {
    Add as AddIcon, ArrowDownward as InIcon, ArrowUpward as OutIcon, Delete as DeleteIcon,
    Edit as EditIcon, Refresh as RefreshIcon, Search as SearchIcon, AccountBalanceWallet as WalletIcon,
} from '@mui/icons-material';
import api from '../services/api';

interface Reseller {
    id: number;
    name: string;
    companyName?: string;
    phone?: string;
    email?: string;
    userId?: number | null;
    commissionPercent?: number;
    balance?: number;
    isActive?: boolean;
    notes?: string;
    createdAt?: string;
}

interface WalletTrx {
    id: number;
    resellerId: number;
    type?: string;
    direction?: string;
    amount: number;
    balanceAfter?: number;
    referenceType?: string;
    referenceId?: number;
    notes?: string;
    createdBy?: number;
    createdAt?: string;
}

const emptyForm = {
    name: '', companyName: '', phone: '', email: '',
    commissionPercent: '0', notes: '', isActive: true, userId: '',
};

const fmtMoney = (v?: number) => `${(v ?? 0).toLocaleString('ar-SY', { maximumFractionDigits: 2 })} ل.س`;
const fmtDate = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleString('ar-SY', { dateStyle: 'short', timeStyle: 'short' });
};

export default function Resellers() {
    const [rows, setRows] = useState<Reseller[]>([]);
    const [search, setSearch] = useState('');
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [dialogOpen, setDialogOpen] = useState(false);
    const [editing, setEditing] = useState<Reseller | null>(null);
    const [form, setForm] = useState({ ...emptyForm });
    const [saving, setSaving] = useState(false);
    const [page, setPage] = useState(0);
    const [rowsPerPage, setRowsPerPage] = useState(25);

    // درج المحفظة
    const [walletFor, setWalletFor] = useState<Reseller | null>(null);
    const [trx, setTrx] = useState<WalletTrx[]>([]);
    const [trxLoading, setTrxLoading] = useState(false);
    const [move, setMove] = useState({ mode: 'topup', amount: '', notes: '' });
    const [moving, setMoving] = useState(false);
    const [confirmDelete, setConfirmDelete] = useState<Reseller | null>(null);

    const load = useCallback(async () => {
        setLoading(true);
        try {
            setError('');
            const res = await api.get('/resellers', { params: { search: search || undefined } });
            setRows(res?.data?.data ?? []);
        } catch (e: any) {
            setError(e?.response?.status === 403
                ? 'لا تملك صلاحية عرض الموزعين (Admin/Accountant/Reseller)'
                : e?.response?.data?.message || 'فشل تحميل قائمة الموزعين');
        } finally {
            setLoading(false);
        }
    }, [search]);

    useEffect(() => { load(); }, [load]);

    useEffect(() => {
        if (!success) return;
        const t = setTimeout(() => setSuccess(''), 4000);
        return () => clearTimeout(t);
    }, [success]);

    const openCreate = () => {
        setEditing(null);
        setForm({ ...emptyForm });
        setDialogOpen(true);
    };

    const openEdit = (r: Reseller) => {
        setEditing(r);
        setForm({
            name: r.name || '',
            companyName: r.companyName || '',
            phone: r.phone || '',
            email: r.email || '',
            commissionPercent: String(r.commissionPercent ?? 0),
            notes: r.notes || '',
            isActive: r.isActive ?? true,
            userId: r.userId ? String(r.userId) : '',
        });
        setDialogOpen(true);
    };

    const save = async () => {
        if (!form.name.trim()) {
            setError('اسم الموزع مطلوب');
            return;
        }
        setSaving(true);
        try {
            setError('');
            const body = {
                name: form.name.trim(),
                companyName: form.companyName.trim() || null,
                phone: form.phone.trim() || null,
                email: form.email.trim() || null,
                commissionPercent: Number(form.commissionPercent) || 0,
                notes: form.notes.trim() || null,
                isActive: form.isActive,
                userId: form.userId ? Number(form.userId) : null,
            };
            if (editing) {
                await api.put(`/resellers/${editing.id}`, body);
                setSuccess('تم تحديث بيانات الموزع');
            } else {
                await api.post('/resellers', body);
                setSuccess('تم إنشاء الموزع');
            }
            setDialogOpen(false);
            await load();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل الحفظ');
        } finally {
            setSaving(false);
        }
    };

    const remove = async () => {
        if (!confirmDelete) return;
        try {
            await api.delete(`/resellers/${confirmDelete.id}`);
            setSuccess('تم حذف الموزع');
            setConfirmDelete(null);
            await load();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل الحذف — قد يكون الموزع مرتبطاً بحسابات أو فواتير');
            setConfirmDelete(null);
        }
    };

    const loadWallet = useCallback(async (resellerId: number) => {
        setTrxLoading(true);
        try {
            const res = await api.get(`/resellers/${resellerId}/wallet`, { params: { page: 1, pageSize: 50 } });
            setTrx(res?.data?.data ?? []);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل تحميل سجل المحفظة');
            setTrx([]);
        } finally {
            setTrxLoading(false);
        }
    }, []);

    const openWallet = (r: Reseller) => {
        setWalletFor(r);
        setMove({ mode: 'topup', amount: '', notes: '' });
        loadWallet(r.id);
    };

    const applyMove = async () => {
        if (!walletFor) return;
        const amount = Number(move.amount);
        if (!amount || amount <= 0) {
            setError('أدخل مبلغاً أكبر من صفر');
            return;
        }
        setMoving(true);
        try {
            setError('');
            const path = move.mode === 'topup' ? 'topup' : 'deduct';
            const res = await api.post(`/resellers/${walletFor.id}/${path}`, { amount, notes: move.notes || null });
            setSuccess(move.mode === 'topup' ? 'تم شحن المحفظة' : 'تم الخصم من المحفظة');
            setMove({ mode: move.mode, amount: '', notes: '' });
            const updated = res?.data?.data;
            if (updated?.balanceAfter !== undefined) {
                setWalletFor((w) => (w ? { ...w, balance: updated.balanceAfter } : w));
            }
            await loadWallet(walletFor.id);
            await load();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشلت حركة المحفظة');
        } finally {
            setMoving(false);
        }
    };

    const totalBalance = rows.reduce((s, r) => s + (r.balance || 0), 0);

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1280, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={2} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>الموزعون</Typography>
                <Chip size="small" label={`${rows.length} موزع`} />
                <Chip size="small" color="info" variant="outlined" label={`أرصدة المحفظات: ${fmtMoney(totalBalance)}`} />
                <Box sx={{ flexGrow: 1 }} />
                <TextField
                    size="small"
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                    placeholder="بحث بالاسم أو الهاتف..."
                    InputProps={{ startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment> }}
                />
                <Button size="small" startIcon={<RefreshIcon />} onClick={load}>تحديث</Button>
                <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>موزع جديد</Button>
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }}>{success}</Alert>}

            <Paper variant="outlined">
                {loading ? (
                    <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                ) : (
                    <>
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>الموزع</TableCell>
                                    <TableCell>الشركة</TableCell>
                                    <TableCell>الهاتف</TableCell>
                                    <TableCell align="center">العمولة</TableCell>
                                    <TableCell align="right">رصيد المحفظة</TableCell>
                                    <TableCell align="center">الحالة</TableCell>
                                    <TableCell align="center">تاريخ الإضافة</TableCell>
                                    <TableCell align="center">إجراءات</TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {rows.length === 0 && (
                                    <TableRow>
                                        <TableCell colSpan={8} align="center">
                                            <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                                لا يوجد موزعون — اضغط «موزع جديد» للبدء
                                            </Typography>
                                        </TableCell>
                                    </TableRow>
                                )}
                                {rows.slice(page * rowsPerPage, page * rowsPerPage + rowsPerPage).map((r) => (
                                    <TableRow key={r.id} hover>
                                        <TableCell>
                                            <Typography variant="body2" fontWeight={700}>{r.name}</Typography>
                                            {r.email && (
                                                <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr' }}>
                                                    {r.email}
                                                </Typography>
                                            )}
                                        </TableCell>
                                        <TableCell>{r.companyName || '—'}</TableCell>
                                        <TableCell sx={{ direction: 'ltr', textAlign: 'right' }}>{r.phone || '—'}</TableCell>
                                        <TableCell align="center">{r.commissionPercent ?? 0}%</TableCell>
                                        <TableCell align="right">
                                            <Typography variant="body2" fontWeight={700} color={(r.balance || 0) < 0 ? 'error' : 'text.primary'}>
                                                {fmtMoney(r.balance)}
                                            </Typography>
                                        </TableCell>
                                        <TableCell align="center">
                                            <Chip size="small" color={r.isActive ? 'success' : 'default'} label={r.isActive ? 'نشط' : 'موقوف'} />
                                        </TableCell>
                                        <TableCell align="center">{fmtDate(r.createdAt)}</TableCell>
                                        <TableCell align="center">
                                            <Stack direction="row" spacing={0.5} justifyContent="center">
                                                <Tooltip title="المحفظة">
                                                    <IconButton size="small" color="primary" onClick={() => openWallet(r)}>
                                                        <WalletIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                                <Tooltip title="تعديل">
                                                    <IconButton size="small" onClick={() => openEdit(r)}>
                                                        <EditIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                                <Tooltip title="حذف">
                                                    <IconButton size="small" color="error" onClick={() => setConfirmDelete(r)}>
                                                        <DeleteIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                            </Stack>
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                        <TablePagination
                            component="div"
                            count={rows.length}
                            rowsPerPageOptions={[10, 25, 50, 100]}
                            rowsPerPage={rowsPerPage}
                            page={page}
                            onPageChange={(_, p) => setPage(p)}
                            onRowsPerPageChange={(e) => { setRowsPerPage(parseInt(e.target.value, 10)); setPage(0); }}
                            labelRowsPerPage="عدد الصفوف:"
                        />
                    </>
                )}
            </Paper>

            {/* إنشاء / تعديل */}
            <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{editing ? `تعديل: ${editing.name}` : 'موزع جديد'}</DialogTitle>
                <DialogContent dividers>
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12} sm={6}>
                            <TextField
                                label="الاسم" required size="small" fullWidth
                                value={form.name}
                                onChange={(e) => setForm({ ...form, name: e.target.value })}
                            />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField
                                label="اسم الشركة" size="small" fullWidth
                                value={form.companyName}
                                onChange={(e) => setForm({ ...form, companyName: e.target.value })}
                            />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField
                                label="الهاتف" size="small" fullWidth inputProps={{ style: { direction: 'ltr' } }}
                                value={form.phone}
                                onChange={(e) => setForm({ ...form, phone: e.target.value })}
                            />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField
                                label="البريد" size="small" fullWidth inputProps={{ style: { direction: 'ltr' } }}
                                value={form.email}
                                onChange={(e) => setForm({ ...form, email: e.target.value })}
                            />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField
                                label="نسبة العمولة %" size="small" fullWidth type="number"
                                value={form.commissionPercent}
                                onChange={(e) => setForm({ ...form, commissionPercent: e.target.value })}
                            />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField
                                label="معرف مستخدم مرتبط ( اختياري )" size="small" fullWidth type="number"
                                value={form.userId}
                                onChange={(e) => setForm({ ...form, userId: e.target.value })}
                                helperText="اربط الموزع بحساب دخول إن وُجد"
                            />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField
                                label="ملاحظات" size="small" fullWidth multiline minRows={2}
                                value={form.notes}
                                onChange={(e) => setForm({ ...form, notes: e.target.value })}
                            />
                        </Grid>
                        <Grid item xs={12}>
                            <FormControlLabel
                                control={
                                    <Switch
                                        checked={form.isActive}
                                        onChange={(e) => setForm({ ...form, isActive: e.target.checked })}
                                    />
                                }
                                label="حساب نشط"
                            />
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDialogOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={save} disabled={saving}>
                        {saving ? 'جارٍ الحفظ...' : 'حفظ'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* تأكيد الحذف */}
            <Dialog open={!!confirmDelete} onClose={() => setConfirmDelete(null)}>
                <DialogTitle>حذف الموزع</DialogTitle>
                <DialogContent>
                    <Typography variant="body2">
                        سيتم حذف «{confirmDelete?.name}» نهائياً. الأرصدة والحركات المرتبطة قد تبقى في السجل المحاسبي.
                    </Typography>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setConfirmDelete(null)}>تراجع</Button>
                    <Button color="error" variant="contained" onClick={remove}>حذف</Button>
                </DialogActions>
            </Dialog>

            {/* درج المحفظة */}
            <Drawer
                open={!!walletFor}
                onClose={() => setWalletFor(null)}
                anchor="left"
                PaperProps={{ sx: { width: { xs: '100%', sm: 520 }, direction: 'rtl', p: 2 } }}
            >
                {walletFor && (
                    <>
                        <Typography variant="h6" fontWeight={800}>محفظة {walletFor.name}</Typography>
                        <Typography variant="subtitle2" color="primary" sx={{ mb: 1 }}>
                            الرصيد الحالي: {fmtMoney(walletFor.balance)}
                        </Typography>
                        <Divider sx={{ mb: 2 }} />

                        <Stack direction="row" spacing={1} sx={{ mb: 2 }}>
                            <Button
                                size="small" variant={move.mode === 'topup' ? 'contained' : 'outlined'}
                                startIcon={<InIcon />}
                                onClick={() => setMove({ ...move, mode: 'topup' })}
                            >شحن</Button>
                            <Button
                                size="small" variant={move.mode === 'deduct' ? 'contained' : 'outlined'}
                                color="error" startIcon={<OutIcon />}
                                onClick={() => setMove({ ...move, mode: 'deduct' })}
                            >خصم</Button>
                        </Stack>
                        <TextField
                            label="المبلغ" size="small" type="number" fullWidth sx={{ mb: 1 }}
                            value={move.amount}
                            onChange={(e) => setMove({ ...move, amount: e.target.value })}
                        />
                        <TextField
                            label="البيان / المرجع" size="small" fullWidth sx={{ mb: 1 }}
                            value={move.notes}
                            onChange={(e) => setMove({ ...move, notes: e.target.value })}
                        />
                        <Button
                            fullWidth variant="contained"
                            color={move.mode === 'topup' ? 'primary' : 'error'}
                            onClick={applyMove} disabled={moving} sx={{ mb: 3 }}
                        >
                            {moving ? 'جارٍ التنفيذ...' : move.mode === 'topup' ? 'تأكيد الشحن' : 'تأكيد الخصم'}
                        </Button>

                        <Typography variant="overline" color="text.secondary">آخر 50 حركة</Typography>
                        {trxLoading ? (
                            <Box sx={{ py: 4, display: 'flex', justifyContent: 'center' }}><CircularProgress size={28} /></Box>
                        ) : (
                            <Table size="small">
                                <TableHead>
                                    <TableRow>
                                        <TableCell>التاريخ</TableCell>
                                        <TableCell>النوع</TableCell>
                                        <TableCell align="right">المبلغ</TableCell>
                                        <TableCell align="right">الرصيد بعد</TableCell>
                                        <TableCell>بيان</TableCell>
                                    </TableRow>
                                </TableHead>
                                <TableBody>
                                    {trx.length === 0 && (
                                        <TableRow><TableCell colSpan={5} align="center">لا توجد حركات بعد</TableCell></TableRow>
                                    )}
                                    {trx.map((t) => (
                                        <TableRow key={t.id}>
                                            <TableCell sx={{ whiteSpace: 'nowrap' }}>{fmtDate(t.createdAt)}</TableCell>
                                            <TableCell>
                                                <Chip
                                                    size="small"
                                                    color={t.direction === 'In' || t.direction === 'in' || t.type === 'TopUp' ? 'success' : 'error'}
                                                    variant="outlined"
                                                    label={t.type || t.direction || 'حركة'}
                                                />
                                            </TableCell>
                                            <TableCell align="right">{fmtMoney(t.amount)}</TableCell>
                                            <TableCell align="right">{fmtMoney(t.balanceAfter)}</TableCell>
                                            <TableCell>
                                                <Typography variant="caption" color="text.secondary">
                                                    {t.notes || (t.referenceType ? `${t.referenceType}#${t.referenceId}` : '—')}
                                                </Typography>
                                            </TableCell>
                                        </TableRow>
                                    ))}
                                </TableBody>
                            </Table>
                        )}
                    </>
                )}
            </Drawer>
        </Box>
    );
}
