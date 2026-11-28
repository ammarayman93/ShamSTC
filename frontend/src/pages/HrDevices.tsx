import { useCallback, useEffect, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
    FormControlLabel, Grid, IconButton, MenuItem, Paper, Stack, Switch, Table, TableBody,
    TableCell, TableHead, TableRow, TextField, Tooltip, Typography,
} from '@mui/material';
import {
    Add as AddIcon, Delete as DeleteIcon, Edit as EditIcon, Lan as LanIcon,
    Lock as LockIcon, Refresh as RefreshIcon, Save as SaveIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { useAuth } from '../context/AuthContext';
import { apiError, fmtDateTime } from '../services/hrMeta';
import { ConfirmDialog } from './HrEmployees';

interface Device {
    id: number;
    name: string;
    location?: string | null;
    model?: string | null;
    protocol: string;
    ipAddress?: string | null;
    port: number;
    apiUsername?: string | null;
    hasPassword: boolean;
    serialNumber?: string | null;
    isActive: boolean;
    isOnline?: boolean;
    lastSeenAt?: string | null;
    lastError?: string | null;
    createdAt?: string;
    punchCount: number;
    unassignedCount: number;
}

const emptyForm = {
    name: '', location: '', model: '', protocol: 'Pull', ipAddress: '', port: '4370',
    apiUsername: '', apiPassword: '', serialNumber: '', isActive: true,
};

export default function HrDevices() {
    const { hasPermission } = useAuth();
    const canManage = hasPermission('hr.devices.manage');

    const [rows, setRows] = useState<Device[]>([]);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [open, setOpen] = useState(false);
    const [editing, setEditing] = useState<Device | null>(null);
    const [form, setForm] = useState({ ...emptyForm });
    const [saving, setSaving] = useState(false);
    const [confirmDelete, setConfirmDelete] = useState<Device | null>(null);

    const notify = (msg: string) => { setSuccess(msg); setError(''); };
    useEffect(() => {
        if (!success) return;
        const t = setTimeout(() => setSuccess(''), 4000);
        return () => clearTimeout(t);
    }, [success]);

    const load = useCallback(async () => {
        setLoading(true);
        try {
            const res = await api.get('/hr/devices');
            setRows(res?.data?.data ?? []);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل أجهزة البصمة'));
        } finally {
            setLoading(false);
        }
    }, []);

    useEffect(() => { load(); }, [load]);

    const openCreate = () => {
        setEditing(null);
        setForm({ ...emptyForm });
        setOpen(true);
    };

    const openEdit = (d: Device) => {
        setEditing(d);
        setForm({
            name: d.name || '',
            location: d.location || '',
            model: d.model || '',
            protocol: d.protocol || 'Pull',
            ipAddress: d.ipAddress || '',
            port: String(d.port || 4370),
            apiUsername: d.apiUsername || '',
            apiPassword: '',
            serialNumber: d.serialNumber || '',
            isActive: d.isActive,
        });
        setOpen(true);
    };

    const save = async () => {
        if (!form.name.trim()) { setError('اسم الجهاز مطلوب'); return; }
        setSaving(true);
        try {
            const body: any = {
                name: form.name.trim(),
                location: form.location.trim() || null,
                model: form.model.trim() || null,
                protocol: form.protocol,
                ipAddress: form.ipAddress.trim() || null,
                port: Number(form.port) || 4370,
                apiUsername: form.apiUsername.trim() || null,
                serialNumber: form.serialNumber.trim() || null,
                isActive: form.isActive,
            };
            // كلمة المرور تُرسل فقط عند الكتابة الجديدة، وإلا بقيت المحفوظة
            if (form.apiPassword) body.apiPassword = form.apiPassword;

            if (editing) {
                await api.put(`/hr/devices/${editing.id}`, body);
                notify('تم تحديث الجهاز');
            } else {
                await api.post('/hr/devices', body);
                notify('تم إضافة جهاز البصمة');
            }
            setOpen(false);
            await load();
        } catch (e: any) {
            setError(apiError(e, 'فشل حفظ الجهاز'));
        } finally {
            setSaving(false);
        }
    };

    const remove = async () => {
        if (!confirmDelete) return;
        try {
            await api.delete(`/hr/devices/${confirmDelete.id}`);
            notify('تم حذف الجهاز');
            setConfirmDelete(null);
            await load();
        } catch (e: any) {
            setError(apiError(e, 'فشل حذف الجهاز'));
            setConfirmDelete(null);
        }
    };

    const toggleActive = async (d: Device, isActive: boolean) => {
        try {
            await api.put(`/hr/devices/${d.id}`, {
                name: d.name, location: d.location, model: d.model, protocol: d.protocol,
                ipAddress: d.ipAddress, port: d.port, apiUsername: d.apiUsername,
                serialNumber: d.serialNumber, isActive,
            });
            notify(isActive ? 'تم تفعيل الجهاز' : 'تم تعطيل الجهاز');
            await load();
        } catch (e: any) {
            setError(apiError(e, 'فشلت تغيير حالة الجهاز'));
        }
    };

    const totalPunches = rows.reduce((s, r) => s + Number(r.punchCount || 0), 0);
    const totalUnassigned = rows.reduce((s, r) => s + Number(r.unassignedCount || 0), 0);

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1280, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>أجهزة البصمة</Typography>
                <Chip size="small" label={`${rows.length} جهاز`} />
                <Chip size="small" color="info" variant="outlined" label={`${totalPunches} بصمة مخزّنة`} />
                {totalUnassigned > 0 && (
                    <Chip size="small" color="warning" label={`${totalUnassigned} بصمة بلا موظف`} />
                )}
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<RefreshIcon />} onClick={load}>تحديث</Button>
                {canManage && (
                    <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>جهاز جديد</Button>
                )}
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }}>{success}</Alert>}

            <Alert severity="info" sx={{ mb: 2 }}>
               Pull = البرنامج يسحب البصمات من عنوان الجهاز عبر HTTP، و Push = الجهاز يدفعها للسيرفر.
                حتى يُفتح منفذ الاستقبال، أدخل بصمات أجهزة Push من صفحة الدوام ← تبويب «البصمات الخام» ←
                «لصق بصمات من برنامج الجهاز». بيانات الدخول تُحفظ مشفّرة على السيرفر ولا تظهر في أي شاشة.
            </Alert>

            <Paper variant="outlined">
                {loading ? (
                    <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                ) : (
                    <Table size="small">
                        <TableHead>
                            <TableRow>
                                <TableCell>الجهاز</TableCell>
                                <TableCell>الطراز</TableCell>
                                <TableCell align="center">البروتوكول</TableCell>
                                <TableCell>العنوان</TableCell>
                                <TableCell align="center">بيانات الدخول</TableCell>
                                <TableCell align="right">البصمات</TableCell>
                                <TableCell align="center">آخر ظهور</TableCell>
                                <TableCell align="center">الحالة</TableCell>
                                {canManage && <TableCell align="center">إجراءات</TableCell>}
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {rows.length === 0 && (
                                <TableRow>
                                    <TableCell colSpan={canManage ? 9 : 8} align="center">
                                        <Typography variant="body2" color="text.secondary" sx={{ py: 3 }}>
                                            لا أجهزة — أضف جهازاً لكل مكان (مكتب، مستودع، برج) ثم اربط كل موظف برقم بصمته
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {rows.map((d) => (
                                <TableRow key={d.id} hover>
                                    <TableCell>
                                        <Typography variant="body2" fontWeight={700}>{d.name}</Typography>
                                        <Typography variant="caption" color="text.secondary" display="block">
                                            {d.location || 'بلا موقع محدد'}
                                            {d.serialNumber ? ` · SN ${d.serialNumber}` : ''}
                                        </Typography>
                                    </TableCell>
                                    <TableCell>{d.model || '—'}</TableCell>
                                    <TableCell align="center">
                                        <Chip size="small" variant="outlined" color={d.protocol === 'Push' ? 'secondary' : 'primary'}
                                            label={d.protocol === 'Push' ? 'دفع من الجهاز' : 'سحب من البرنامج'} />
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="body2" sx={{ direction: 'ltr', textAlign: 'right' }}>
                                            {d.ipAddress ? `${d.ipAddress}:${d.port}` : '—'}
                                        </Typography>
                                    </TableCell>
                                    <TableCell align="center">
                                        <Stack direction="row" spacing={0.5} justifyContent="center" alignItems="center">
                                            <Typography variant="caption" sx={{ direction: 'ltr' }}>{d.apiUsername || '—'}</Typography>
                                            {d.hasPassword
                                                ? <Tooltip title="كلمة المرور محفوظة ومشفّرة"><LockIcon fontSize="inherit" color="disabled" /></Tooltip>
                                                : <Chip size="small" color="warning" variant="outlined" label="بلا كلمة مرور" />}
                                        </Stack>
                                    </TableCell>
                                    <TableCell align="right">
                                        <Typography variant="body2">{d.punchCount}</Typography>
                                        {d.unassignedCount > 0 && (
                                            <Typography variant="caption" color="warning.main">
                                                {d.unassignedCount} غير مسندة
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell align="center">
                                        <Stack spacing={0.25} alignItems="center">
                                            <Chip size="small" color={d.isOnline ? 'success' : 'default'}
                                                label={d.isOnline ? 'متصل' : 'غير متأكد'} />
                                            <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr' }}>
                                                {fmtDateTime(d.lastSeenAt)}
                                            </Typography>
                                            {d.lastError && (
                                                <Tooltip title={d.lastError}>
                                                    <Typography variant="caption" color="error.main" noWrap sx={{ maxWidth: 160 }}>
                                                        {d.lastError}
                                                    </Typography>
                                                </Tooltip>
                                            )}
                                        </Stack>
                                    </TableCell>
                                    <TableCell align="center">
                                        <Switch size="small" checked={d.isActive} disabled={!canManage}
                                            onChange={(e) => toggleActive(d, e.target.checked)} />
                                    </TableCell>
                                    {canManage && (
                                        <TableCell align="center">
                                            <Stack direction="row" spacing={0.5} justifyContent="center">
                                                <Tooltip title="تعديل">
                                                    <IconButton size="small" onClick={() => openEdit(d)}><EditIcon fontSize="small" /></IconButton>
                                                </Tooltip>
                                                <Tooltip title="حذف">
                                                    <IconButton size="small" color="error" onClick={() => setConfirmDelete(d)}>
                                                        <DeleteIcon fontSize="small" />
                                                    </IconButton>
                                                </Tooltip>
                                            </Stack>
                                        </TableCell>
                                    )}
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                )}
            </Paper>

            <Dialog open={open} onClose={() => setOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{editing ? `تعديل: ${editing.name}` : 'جهاز بصمة جديد'}</DialogTitle>
                <DialogContent dividers>
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12} sm={7}>
                            <TextField fullWidth required size="small" label="اسم الجهاز"
                                placeholder="بصامة المكتب الرئيسي"
                                value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={5}>
                            <TextField fullWidth size="small" label="الموقع"
                                value={form.location} onChange={(e) => setForm({ ...form, location: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" label="الطراز" placeholder="iFace 702"
                                value={form.model} onChange={(e) => setForm({ ...form, model: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" label="الرقم التسلسلي" inputProps={{ style: { direction: 'ltr' } }}
                                value={form.serialNumber} onChange={(e) => setForm({ ...form, serialNumber: e.target.value })}
                                helperText="يُطبَّق عليه البصمات القادمة Push — لا يتكرر لجهازين" />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" select label="طريقة الوصول" value={form.protocol}
                                onChange={(e) => setForm({ ...form, protocol: e.target.value })}>
                                <MenuItem value="Pull">سحب من البرنامج</MenuItem>
                                <MenuItem value="Push">دفع من الجهاز</MenuItem>
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={5}>
                            <TextField fullWidth size="small" label="عنوان الجهاز IP" inputProps={{ style: { direction: 'ltr' } }}
                                value={form.ipAddress} onChange={(e) => setForm({ ...form, ipAddress: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={3}>
                            <TextField fullWidth size="small" type="number" label="المنفذ" inputProps={{ min: 1, max: 65535, style: { direction: 'ltr' } }}
                                value={form.port} onChange={(e) => setForm({ ...form, port: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" label="مستخدم الجهاز" inputProps={{ style: { direction: 'ltr' } }}
                                value={form.apiUsername} onChange={(e) => setForm({ ...form, apiUsername: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" type="password" label="كلمة مرور الجهاز" autoComplete="new-password"
                                inputProps={{ style: { direction: 'ltr' } }}
                                value={form.apiPassword} onChange={(e) => setForm({ ...form, apiPassword: e.target.value })}
                                helperText={editing ? 'اتركها فارغة للإبقاء على الكلمة المحفوظة' : 'تُخزَّن مشفّرة ولا تُعرض لاحقاً'} />
                        </Grid>
                        <Grid item xs={12}>
                            <FormControlLabel
                                control={<Switch checked={form.isActive}
                                    onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />}
                                label="الجهاز مفعّل"
                            />
                        </Grid>
                        <Grid item xs={12}>
                            <Alert severity="info" icon={<LanIcon fontSize="inherit" />}>
                                {form.protocol === 'Push'
                                    ? 'اضبط في الجهاز عنوان السيرفر ومنفذ الاستقبال، وضع رقم البصمة نفسه المسجّل لكل موظف في صفحته.'
                                    : 'السحب يحتاج أن يفتح الجهاز منفذ HTTP وأن يكون السيرفر قادراً على الوصول إليه، مع مستخدم وكلمة مرور صالحين.'}
                            </Alert>
                        </Grid>
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setOpen(false)}>إلغاء</Button>
                    <Button variant="contained" startIcon={<SaveIcon />} onClick={save} disabled={saving}>
                        {saving ? 'جارٍ الحفظ…' : 'حفظ'}
                    </Button>
                </DialogActions>
            </Dialog>

            <ConfirmDialog
                open={!!confirmDelete}
                title="حذف جهاز البصمة"
                message={`حذف ${confirmDelete?.name || ''} يحذف بصمه الخام المرتبطة به. إن كانت عليه بصمات فسيُرفض الحذف — عطّل الجهاز بدل حذفه.`}
                onCancel={() => setConfirmDelete(null)}
                onConfirm={remove}
            />
        </Box>
    );
}
