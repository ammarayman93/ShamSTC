import { useCallback, useEffect, useState } from 'react';
import {
    Box, Typography, Paper, Table, TableBody, TableCell, TableContainer, TableHead,
    TableRow, Button, Chip, IconButton, Dialog, DialogTitle, DialogContent, DialogActions,
    TextField, Alert, CircularProgress, Tooltip, Stack, Divider,
} from '@mui/material';
import {
    Add as AddIcon, Refresh as RefreshIcon, Edit as EditIcon, Delete as DeleteIcon,
    CloudSync as SyncIcon, Visibility as ShowIcon, VisibilityOff as HideIcon,
    History as HistoryIcon,
} from '@mui/icons-material';
import { Link as RouterLink } from 'react-router-dom';
import api from '../services/api';
import InlineError from '../components/InlineError';
import { useConfirm } from '../components/Confirm';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';

/**
 * سطرٌ من جدول nas في قاعدة RADIUS، إلى جانبِ بطاقةِ السيرفر الذي يشير إليه.
 * السرُّ طولٌ ومصدرٌ لا قيمة — العمودُ نسخةٌ صريحةٌ من مفتاحٍ حيّ.
 */
interface NasRow {
    deviceId?: number | null;
    nasId?: number | null;
    name?: string;
    region?: string;
    serverMode?: string;
    host?: string;
    registered: boolean;
    orphan: boolean;
    type?: string;
    description?: string;
    secretFrom?: string;
    secretLength: number;
    /** null = القائمة غير مضبوطة عندنا: لم نقرأْ، فليست الإجابةُ «ممنوع». */
    allowedByClientsConf?: boolean | null;
}

interface Board {
    /** false = «لم تُقرأ» — لا يجوز عرضُها كفراغ. */
    readable: boolean;
    globalSecretConfigured: boolean;
    readClientsFromNas: boolean;
    allowedClientsConfigured: boolean;
    allowedClients: string[];
    rows: NasRow[];
}

interface ChangeRow {
    id: number;
    date: string;
    action: string;
    entityId: number;
    username?: string;
    outcome?: string;
    details?: string;
}

const emptyForm = { nasName: '', shortName: '', type: 'mikrotik', secret: '', description: '' };

/** ما يُقرأ من السطرِ في سجلِّ التدقيقِ باسمِ عربيٍّ، فلا يُتركَ المستخدمُ يخمّنُ الأفعال. */
const actionLabels: Record<string, string> = {
    CreateNas: 'أضاف سطرًا',
    UpdateNas: 'عدّل سطرًا',
    DeleteNas: 'حذف سطرًا',
    SyncNas: 'سجّل السيرفرات دفعةً',
    RegisterNas: 'سجّل من بطاقة جهاز',
    UnregisterNas: 'حذف مع بطاقة الجهاز',
};

export default function RadiusNas() {
    const ask = useConfirm();
    const { hasAnyPermission, isAdmin } = useAuth();
    const canManage = hasAnyPermission('mikrotik.manage');

    const [board, setBoard] = useState<Board | null>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [notice, setNotice] = useState('');

    const [dialogOpen, setDialogOpen] = useState(false);
    const [editingId, setEditingId] = useState<number | null>(null);
    const [form, setForm] = useState(emptyForm);
    const [dialogError, setDialogError] = useState('');
    const [saving, setSaving] = useState(false);
    const [showSecret, setShowSecret] = useState(false);

    const [syncing, setSyncing] = useState(false);
    const [changes, setChanges] = useState<ChangeRow[] | null>(null);
    const [changesError, setChangesError] = useState('');

    const fetchBoard = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const res = await api.get('/radius/nas');
            const payload = res.data?.data ?? res.data;
            setBoard({
                readable: payload?.readable === true,
                globalSecretConfigured: payload?.globalSecretConfigured === true,
                readClientsFromNas: payload?.readClientsFromNas === true,
                allowedClientsConfigured: payload?.allowedClientsConfigured === true,
                allowedClients: Array.isArray(payload?.allowedClients) ? payload.allowedClients : [],
                rows: Array.isArray(payload?.rows) ? payload.rows : [],
            });
            noteRead('سطور جدول nas');
        } catch (err: any) {
            // فراغٌ هنا كذبةٌ: الجدولُ قد يكون ملياناً ونحن لم نصل إليه.
            noteUnread('سطور جدول nas', err);
            setError(err.response?.data?.message || 'تعذّرت قراءة جدول nas من قاعدة RADIUS');
            setBoard(null);
        } finally {
            setLoading(false);
        }
    }, []);

    const fetchChanges = useCallback(async () => {
        try {
            const res = await api.get('/radius/nas/changes', { params: { take: 40 } });
            const payload = res.data?.data ?? res.data;
            setChanges(Array.isArray(payload?.items) ? payload.items : []);
            setChangesError('');
            noteRead('سجل تغيّرات nas');
        } catch (err: any) {
            setChanges(null);
            noteUnread('سجل تغيّرات nas', err);
            setChangesError(err.response?.data?.message || 'تعذّر قراءة سجل تغيّرات الجدول');
        }
    }, []);

    useEffect(() => {
        fetchBoard();
        fetchChanges();
    }, [fetchBoard, fetchChanges]);

    const openCreate = () => {
        setEditingId(null);
        setForm(emptyForm);
        setDialogError('');
        setShowSecret(false);
        setDialogOpen(true);
    };

    const openEdit = (row: NasRow) => {
        if (row.nasId == null) return;
        setEditingId(row.nasId);
        setForm({
            nasName: row.host || '',
            shortName: row.name || '',
            type: row.type || 'mikrotik',
            secret: '',
            description: row.description || '',
        });
        setDialogError('');
        setShowSecret(false);
        setDialogOpen(true);
    };

    const save = async () => {
        setSaving(true);
        setDialogError('');
        try {
            const res = editingId == null
                ? await api.post('/radius/nas', form)
                : await api.put(`/radius/nas/${editingId}`, form);
            setDialogOpen(false);
            const message = res.data?.message || 'حُفظ السطر في جدول nas';
            setNotice(message);
            await fetchBoard();
            await fetchChanges();
        } catch (err: any) {
            // الفشلُ داخلَ الحوارِ يجبُ أن يُرى فيه، لا خلفَه.
            setDialogError(err.response?.data?.message || 'تعذّر حفظ السطر — راجع سجل الخادم');
        } finally {
            setSaving(false);
        }
    };

    const remove = async (row: NasRow) => {
        if (row.nasId == null) return;
        const ok = await ask(
            `سيُحذف ${row.host || 'هذا العنوان'} من جدول nas.\n\n`
            + 'الحذفُ من الجدولِ لا يوقفُ الراوتر: الذي يفتحُ البابَ هو clients.conf، '
            + 'وقد يتغيّرُ حسابُ الاستخدام المتزامن إن كانت له جلساتٌ حيّة.',
            { title: 'حذف سطر من nas', confirmText: 'احذف', danger: true }
        );
        if (!ok) return;
        setError('');
        try {
            const res = await api.delete(`/radius/nas/${row.nasId}`);
            setNotice(res.data?.message || 'حُذف السطر من جدول nas');
            await fetchBoard();
            await fetchChanges();
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّر حذف السطر — راجع سجل الخادم');
        }
    };

    /**
     * إعادةُ تسجيلِ السيرفراتِ كلِّها: كتابةٌ في القاعدةِ وحدَها، لا تلمسُ راوتراً ولا
     * تعيدُ توليدَ clients.conf.
     */
    const syncAll = async () => {
        setSyncing(true);
        setError('');
        try {
            const res = await api.post('/radius/nas/sync');
            setNotice(res.data?.message || 'انتهت إعادة التسجيل في جدول nas');
            await fetchBoard();
            await fetchChanges();
        } catch (err: any) {
            setError(err.response?.data?.message || 'تعذّرت إعادة التسجيل في جدول nas');
        } finally {
            setSyncing(false);
        }
    };

    const rows = board?.rows ?? [];
    const registered = rows.filter((r) => r.registered).length;
    const refused = rows.filter((r) => r.registered && r.allowedByClientsConf === false).length;

    return (
        <Box sx={{ direction: 'rtl' }}>
            <Stack direction={{ xs: 'column', md: 'row' }} spacing={1.5}
                alignItems={{ md: 'center' }} justifyContent="space-between" sx={{ mb: 2 }}>
                <Box>
                    <Typography variant="h5" fontWeight={700}>جدول NAS — عملاء RADIUS</Typography>
                    <Typography variant="body2" color="text.secondary">
                    السطورُ التي يقرأُها RADIUS ليعرفَ من أين تأتي الطلبات. الكتابةُ هنا كتابةٌ
                    في قاعدةِ RADIUS وحدَها، ولا قيمةَ سرٍّ تظهرُ في هذه اللوحة.
                    </Typography>
                    {board?.readable && (
                        <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 0.5 }}>
                            {`${registered} سطرًا في الجدول · ${rows.length - registered} بطاقةً بلا سطر`
                                + (refused > 0 ? ` · ${refused} عنوانًا ليس في clients.conf` : '')}
                        </Typography>
                    )}
                </Box>
                <Stack direction="row" spacing={1} flexWrap="wrap" useFlexGap>
                    {isAdmin && (
                        <Tooltip title="صفحةُ الأدمنِ لكشفِ قيمةِ سطرٍ أو سرِّ جهازٍ أو السرِّ العامِّ — لا تُفتحُ إلا بأمرٍ صريحٍ وكلُّ كشفٍ فيها مكتوبٌ في السجل.">
                            <Button startIcon={<ShowIcon />} color="inherit" component={RouterLink} to="/secrets">
                                الأسرار
                            </Button>
                        </Tooltip>
                    )}
                    <Button startIcon={loading ? <CircularProgress size={18} /> : <RefreshIcon />}
                        onClick={fetchBoard} disabled={loading}>
                        تحديث
                    </Button>
                    {canManage && (
                        <Button startIcon={syncing ? <CircularProgress size={18} /> : <SyncIcon />}
                            onClick={syncAll} disabled={syncing}>
                            سجّل السيرفرات في nas
                        </Button>
                    )}
                    {canManage && (
                        <Button variant="contained" startIcon={<AddIcon />} onClick={openCreate}>
                            سطر جديد
                        </Button>
                    )}
                </Stack>
            </Stack>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {notice && (
                <Alert severity="info" sx={{ mb: 2 }} onClose={() => setNotice('')}>{notice}</Alert>
            )}

            {board && !board.readable && (
                <Alert severity="warning" sx={{ mb: 2 }} action={
                    <Button size="small" onClick={fetchBoard}>إعادة المحاولة</Button>
                }>
                    لم تُقرأ قاعدة RADIUS، فلا فرقَ لدينا الآن بين «الجدول فارغ» و«الجدول مليان» —
                    لا تحكم على السطور من هنا. تحقق من RadiusConnection في الخادم ثم أعد القراءة.
                </Alert>
            )}

            {board?.readable && !board.readClientsFromNas && (
                <Alert severity="info" sx={{ mb: 2 }}>
                    القرارُ في clients.conf لا في هذا الجدول (read_clients=no)، فالسطرُ هنا لا
                    يفتحُ باباً لراوتر.{' '}
                    {board.allowedClientsConfigured
                        ? `ما يسمعُ به الراديوس: ${board.allowedClients.join('، ')}. `
                        : 'قائمةُ المضيفينِ المسموحينِ غيرُ مضبوطةٍ في بيئةِ المنصة، فلا حكمَ على العناوين. '}
                    عنوانٌ جديدٌ يحتاج RADIUS_ALLOWED_CLIENTS ثم إعادةَ إنشاءِ حاويةِ radius.
                </Alert>
            )}

            {board?.readable && board.readClientsFromNas && (
                <Alert severity="success" sx={{ mb: 2 }}>
                    الراديوس يقرأ العملاءَ من جدول nas (read_clients=yes): كلُّ سطرٍ هنا نافذٌ
                    كما هو، والسرُّ الفرديُّ معمولٌ به عندَ المصادقة.
                </Alert>
            )}

            {board?.readable && !board.globalSecretConfigured && (
                <Alert severity="info" sx={{ mb: 2 }}>
                    السرّ العام (RadiusServer:Secret) غير مضبوط، فعمودُ «السرّ» يقيس طولَ ما في
                    الجدول ولا يقارنُه بشيء: كلُّ سطرٍ فيه سرٌّ فهو «جهاز» بهذا المقياس.
                </Alert>
            )}

            {loading && !board ? (
                <Box sx={{ display: 'flex', justifyContent: 'center', py: 6 }}><CircularProgress /></Box>
            ) : (
                <TableContainer component={Paper} sx={{ borderRadius: 3, boxShadow: 2 }}>
                    <Table size="medium">
                        <TableHead>
                            <TableRow sx={{ bgcolor: 'action.hover' }}>
                                <TableCell sx={{ fontWeight: 700 }}>السيرفر</TableCell>
                                <TableCell sx={{ fontWeight: 700 }}>nasname</TableCell>
                                <TableCell sx={{ fontWeight: 700 }}>النوع</TableCell>
                                <TableCell sx={{ fontWeight: 700 }}>السرّ</TableCell>
                                <TableCell sx={{ fontWeight: 700 }}>clients.conf</TableCell>
                                <TableCell sx={{ fontWeight: 700 }}>الحالة</TableCell>
                                <TableCell sx={{ fontWeight: 700 }} align="center">إجراءات</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {!board && (
                                <TableRow>
                                    <TableCell colSpan={7} align="center" sx={{ py: 6 }}>
                                        <Typography color="text.secondary">
                                            لم تُقرأ بعدُ — حدّث الصفحة أو أعد المحاولة من التنبيه أعلاه
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {board && !board.readable && (
                                <TableRow>
                                    <TableCell colSpan={7} align="center" sx={{ py: 6 }}>
                                        <Typography color="text.secondary">
                                            لا سطورَ مقروءةٍ من قاعدة RADIUS — الجدولُ لم يُقرأ،
                                            وهذا لا يعني أنه فارغ.
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {board?.readable && rows.length === 0 && (
                                <TableRow>
                                    <TableCell colSpan={7} align="center" sx={{ py: 6 }}>
                                        <Typography color="text.secondary">
                                            جدول nas فارغٌ فعلاً: لا راوترَ مسجَّلٌ عميلاً في RADIUS.
                                            اضغط «سجّل السيرفرات في nas» أو أضف سطرًا بيدك.
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {board?.readable && rows.map((r, i) => (
                                <TableRow key={`${r.host || 'بدون عنوان'}-${r.nasId ?? r.deviceId ?? i}`} hover>
                                    <TableCell>
                                        <Typography fontWeight={600}>
                                            {r.name || (r.orphan ? 'سجلٌّ بلا جهاز' : '—')}
                                        </Typography>
                                        {(r.region || r.serverMode) && (
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {[r.region, r.serverMode].filter(Boolean).join(' · ')}
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Typography variant="body2" fontFamily="monospace" dir="ltr">
                                            {r.host || '—'}
                                        </Typography>
                                    </TableCell>
                                    <TableCell>
                                        <Chip label={r.registered ? r.type || 'nas' : '—'} size="small" variant="outlined" />
                                        {r.description && (
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {r.description}
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Tooltip title="هذه اللوحةُ لا تعرضُ قيمةَ السرّ: الطولُ ومصدرُه فقط. القيمةُ تخرجُ من صفحة «الأسرار وكلمات السر» للأدمنِ وحدَه، سطرًا سطرًا وبسطرٍ في السجل.">
                                            <Chip
                                                size="small"
                                                color={r.secretFrom === 'بلا سرّ' ? 'error' : 'default'}
                                                label={r.secretFrom
                                                    ? `${r.secretFrom} · ${r.secretLength} محرفاً`
                                                    : '—'}
                                            />
                                        </Tooltip>
                                    </TableCell>
                                    <TableCell>
                                        {r.registered ? (
                                            r.allowedByClientsConf === true ? (
                                                <Chip size="small" color="success" label="مسموعٌ به" />
                                            ) : r.allowedByClientsConf === false ? (
                                                <Tooltip title="الراديوس سيرفضُ طلباتِ هذا الراوتر رغمَ السطرِ المكتوب، حتى يُضافَ العنوانُ إلى RADIUS_ALLOWED_CLIENTS.">
                                                    <Chip size="small" color="error" label="ليس في القائمة" />
                                                </Tooltip>
                                            ) : (
                                                <Chip size="small" label="لم تُقرأ القائمة" />
                                            )
                                        ) : (
                                            <Chip size="small"
                                                label={r.allowedByClientsConf === true ? 'مسموعٌ به'
                                                    : r.allowedByClientsConf === false ? 'ليس في القائمة'
                                                        : 'لم تُقرأ القائمة'}
                                                color={r.allowedByClientsConf === true ? 'success'
                                                    : r.allowedByClientsConf === false ? 'warning' : 'default'} />
                                        )}
                                    </TableCell>
                                    <TableCell>
                                        <Chip
                                            size="small"
                                            color={r.registered ? (r.orphan ? 'warning' : 'success') : 'default'}
                                            label={r.registered ? (r.orphan ? 'يتيمٌ في nas' : 'مسجَّل') : 'غير مسجَّل'}
                                        />
                                        {!r.registered && (
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {r.host
                                                    ? 'لهذه البطاقةِ عنوانٌ يسمعُ به الراديوسُ لكن لا سطرَ له في الجدول'
                                                    : 'لا عنوانَ وصولٍ في البطاقة، فلا سطرَ يُكتب'}
                                            </Typography>
                                        )}
                                        {r.orphan && (
                                            <Typography variant="caption" color="warning.main" display="block">
                                                بقيَ في الجدول بعد تغيير العنوان أو حذف الجهاز
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell align="center">
                                        {canManage && (
                                            <>
                                                <Tooltip title={r.nasId != null ? 'تعديل السطر' : 'أضف سطرًا بهذا العنوان'}>
                                                    <IconButton size="small" onClick={() => r.nasId != null ? openEdit(r) : openCreate()}>
                                                        {r.nasId != null ? <EditIcon fontSize="small" /> : <AddIcon fontSize="small" />}
                                                    </IconButton>
                                                </Tooltip>
                                                {r.nasId != null && (
                                                    <IconButton size="small" color="error" onClick={() => remove(r)}>
                                                        <DeleteIcon fontSize="small" />
                                                    </IconButton>
                                                )}
                                            </>
                                        )}
                                        {!canManage && <Typography variant="caption" color="text.secondary">قراءة فقط</Typography>}
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                </TableContainer>
            )}

            <Paper sx={{ mt: 3, p: 2, borderRadius: 3, boxShadow: 2 }}>
                <Stack direction="row" spacing={1} alignItems="center" sx={{ mb: 1 }}>
                    <HistoryIcon fontSize="small" />
                    <Typography fontWeight={700}>سجل تغيّرات الجدول</Typography>
                    <Box sx={{ flexGrow: 1 }} />
                    <Button size="small" component={RouterLink} to="/audit" color="inherit">
                        السجل الكامل
                    </Button>
                </Stack>
                <Divider sx={{ mb: 1 }} />
                {changesError && <Alert severity="warning" sx={{ mb: 1 }}>{changesError}</Alert>}
                {!changesError && changes === null && (
                    <Typography variant="body2" color="text.secondary">لم تُقرأ التغيّرات بعدُ.</Typography>
                )}
                {!changesError && changes?.length === 0 && (
                    <Typography variant="body2" color="text.secondary">
                        لا تغيّرَ مكتوبٌ في nas من هذه اللوحةِ أو من بطاقاتِ السيرفراتِ بعدُ.
                    </Typography>
                )}
                {changes?.map((c) => (
                    <Box key={c.id} sx={{ mb: 1.25 }}>
                        <Stack direction="row" spacing={1} alignItems="center" flexWrap="wrap" useFlexGap>
                            <Chip size="small" variant="outlined"
                                label={actionLabels[c.action] || c.action}
                                color={c.outcome && c.outcome !== 'Success' ? 'error' : 'default'} />
                            <Typography variant="caption" color="text.secondary">
                                {new Date(c.date).toLocaleString('ar-SY')}
                                {c.username ? ` · ${c.username}` : ''}
                            </Typography>
                        </Stack>
                        {c.details && (
                            <Typography variant="body2" sx={{ mt: 0.25, whiteSpace: 'pre-line' }} dir="rtl">
                                {c.details}
                            </Typography>
                        )}
                    </Box>
                ))}
            </Paper>

            <Dialog open={dialogOpen} onClose={() => setDialogOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{editingId == null ? 'سطر جديد في جدول nas' : `تعديل السطر ${editingId}`}</DialogTitle>
                <DialogContent>
                    <InlineError message={dialogError} onClear={() => setDialogError('')} />
                    <TextField
                        fullWidth margin="dense" label="nasname" value={form.nasName}
                        onChange={(e) => setForm({ ...form, nasName: e.target.value })}
                        helperText="العنوانُ الذي يرى الراديوسُ الطلباتِ قادمةً منه: IP الجهازِ أو عنوانُ النفق."
                        inputProps={{ maxLength: 128, dir: 'ltr' }}
                    />
                    <TextField
                        fullWidth margin="dense" label="shortname" value={form.shortName}
                        onChange={(e) => setForm({ ...form, shortName: e.target.value })}
                        helperText="اسمٌ قصيرٌ للشارةِ في السطورِ والتقارير (٣٢ محرفاً)."
                        inputProps={{ maxLength: 32 }}
                    />
                    <TextField
                        fullWidth margin="dense" label="النوع" value={form.type}
                        onChange={(e) => setForm({ ...form, type: e.target.value })}
                        helperText="كما في مخطط FreeRADIUS — للمايكروتيك اكتب mikrotik."
                        inputProps={{ maxLength: 30, dir: 'ltr' }}
                    />
                    <TextField
                        fullWidth margin="dense" label="سر RADIUS" type={showSecret ? 'text' : 'password'}
                        value={form.secret}
                        onChange={(e) => setForm({ ...form, secret: e.target.value })}
                        helperText={editingId == null
                            ? 'اتركه فارغاً ليُكتبَ السرُّ العام. لا يظهرُ في اللوحةِ بعدَ الحفظِ إلا الطولُ والمصدر.'
                            : 'اتركه فارغاً لتُبقي المكتوب. اكتبهُ ليُستبدلَ على هذا السطرِ وحدَه.'}
                        inputProps={{ maxLength: 60, dir: 'ltr' }}
                        InputProps={{
                            endAdornment: (
                                <IconButton size="small" onClick={() => setShowSecret((v) => !v)}>
                                    {showSecret ? <HideIcon fontSize="small" /> : <ShowIcon fontSize="small" />}
                                </IconButton>
                            )
                        }}
                    />
                    <TextField
                        fullWidth margin="dense" multiline minRows={2} label="الوصف" value={form.description}
                        onChange={(e) => setForm({ ...form, description: e.target.value })}
                        helperText="ينفعُ مكاناً لذكرِ منفذِ API والبرجِ الذي يخدمهُ السطر (٢٠٠ محرف)."
                        inputProps={{ maxLength: 200 }}
                    />
                    {board?.readable && !board.readClientsFromNas && (
                        <Alert severity="info" sx={{ mt: 2 }}>
                            الحفظُ يكتبُ في الجدولِ ولا يضيفُ العنوانَ إلى clients.conf. إن كان
                            العنوانُ جديداً على الراديوسِ فسيُرفضُ طلبُه حتى تُعدَّل البيئةُ وتُعادَ
                            إنشاءَ حاويةُ radius.
                        </Alert>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDialogOpen(false)} color="inherit" disabled={saving}>تراجع</Button>
                    <Button onClick={save} variant="contained" disabled={saving || !form.nasName.trim()}>
                        {saving ? <CircularProgress size={20} /> : 'احفظ'}
                    </Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}
