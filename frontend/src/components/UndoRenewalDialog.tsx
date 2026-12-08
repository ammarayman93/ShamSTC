import { useEffect, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
    DialogTitle, Divider, Stack, Table, TableBody, TableCell, TableHead, TableRow,
    TextField, Typography,
} from '@mui/material';
import { Undo as UndoIcon } from '@mui/icons-material';
import api from '../services/api';
import { priced } from '../services/money';
import InlineError from './InlineError';

interface RenewalRow {
    renewalId: number;
    clientId: number;
    username?: string;
    renewedAt: string;
    performedBy?: string;
    status: string;
    undoneAt?: string;
    undoneBy?: string;
    currentEndDate?: string;
    restoredEndDate?: string;
    currentPlanName?: string;
    restoredPlanName?: string;
    amount?: number;
    currency?: string;
    cashBoxName?: string;
    invoiceNumber?: string;
    daysAdded?: number;
    canUndo: boolean;
    blockers: string[];
    notes: string[];
    warnings: string[];
}

const day = (v?: string) => (v ? new Date(v).toLocaleDateString('ar-EG') : '—');
const errMsg = (e: any, fallback: string) =>
    e?.response?.data?.message || e?.response?.data?.Message || fallback;

/**
 * شاشةُ لقطاتِ التجديدِ والتراجعِ عنها. التراجعُ لا يُمحى بهِ مالٌ بخمّنٍ: كلُّ سطرٍ
 * هنا لقطةٌ حفظَها التجديدُ نفسُهُ — تاريخُ البطاقةِ قبلَهُ، وباقتُهُ، ورقمُ فاتورتِهِ
 * ودفعَتِهِ وحركَةِ صندوقِهِ. المعاينةُ تسبقُ التنفيذَ، والتنفيذُ يحتاجُ سبباً مكتوباً
 * لأنّ فيهِ حذفَ فاتورةٍ وردَّ قبضٍ، والحواجزُ يقرأُها الخادمُ لا المتصفحُ.
 */
export default function UndoRenewalDialog({
    open, clientId, clientName, onClose, onUndone,
}: {
    open: boolean;
    clientId: number | null;
    clientName?: string;
    onClose: () => void;
    onUndone?: () => void;
}) {
    const [rows, setRows] = useState<RenewalRow[]>([]);
    const [preview, setPreview] = useState<RenewalRow | null>(null);
    const [reason, setReason] = useState('');
    const [busy, setBusy] = useState<'' | 'list' | 'preview' | 'undo'>('');
    const [error, setError] = useState('');
    const [message, setMessage] = useState('');

    useEffect(() => {
        if (!open || !clientId) return;
        let alive = true;
        setBusy('list');
        setError('');
        setMessage('');
        api.get(`/clients/${clientId}/renewals`, { params: { take: 50 } })
            .then((res) => {
                if (!alive) return;
                setRows(res.data?.data?.items ?? []);
            })
            .catch((e) => { if (alive) setError(errMsg(e, 'لم تُقرأْ لقطاتُ التجديدِ.')); })
            .finally(() => { if (alive) setBusy(''); });
        return () => { alive = false; };
    }, [open, clientId]);

    const openPreview = async (row: RenewalRow) => {
        setBusy('preview');
        setError('');
        try {
            const res = await api.post(`/clients/renewals/${row.renewalId}/undo`, { apply: false });
            setPreview(res.data?.data ?? row);
            setReason('');
        } catch (e) {
            setError(errMsg(e, 'تعذّرتْ معاينةُ التراجعِ.'));
        } finally {
            setBusy('');
        }
    };

    const applyUndo = async () => {
        if (!preview) return;
        setBusy('undo');
        setError('');
        try {
            const res = await api.post(`/clients/renewals/${preview.renewalId}/undo`,
                { apply: true, reason: reason.trim() });
            setMessage(res.data?.message || 'رَجَعَ التجديدُ.');
            setPreview(null);
            const list = await api.get(`/clients/${preview.clientId}/renewals`, { params: { take: 50 } });
            setRows(list.data?.data?.items ?? []);
            onUndone?.();
        } catch (e) {
            // المعاينةُ تبقى مفتوحةً بعدَ الرفضِ: الحاجزُ يُقرأُ ولا يسقطُ خلفَ الستارِ.
            setError(errMsg(e, 'التراجعُ مرفوضٌ، ولم يتغيّرْ شيءٌ.'));
        } finally {
            setBusy('');
        }
    };

    const closeAll = () => {
        setPreview(null);
        setError('');
        onClose();
    };

    return (
        <>
            <Dialog open={open} onClose={closeAll} fullWidth maxWidth="md">
                <DialogTitle>تراجعاتُ التجديدِ{clientName ? ` — ${clientName}` : ''}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    {message && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setMessage('')}>{message}</Alert>}
                    <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                        كلُّ سطرٍ تجديدٌ حفِظَ حالَتَهُ قبلَ اللمسِ. الرجوعُ يردُّ التاريخَ والباقةَ
                        والفاتورةَ والقبضَ كما كانتْ، ولا يمسُّ غيرَ ذلكَ التجديدِ.
                    </Typography>

                    {busy === 'list' ? (
                        <Stack direction="row" spacing={1} alignItems="center" sx={{ py: 3 }}>
                            <CircularProgress size={20} />
                            <Typography variant="body2">تُقرأُ اللقطاتُ…</Typography>
                        </Stack>
                    ) : rows.length === 0 ? (
                        <Alert severity="info">
                            لا لقطةَ تجديدٍ محفوظةً لهذا العميلِ. اللقطةُ تُكتبُ معَ كلِّ تجديدٍ
                            بعدَ هذهِ النسخةِ، فالتراجعُ عن تجديدٍ أقدمَ يتحوّلُ تخميناً فيُرفضُ.
                        </Alert>
                    ) : (
                        <Table size="small">
                            <TableHead>
                                <TableRow>
                                    <TableCell>التجديدُ</TableCell>
                                    <TableCell>يرجعُ القطعُ من</TableCell>
                                    <TableCell>إلى</TableCell>
                                    <TableCell>المالُ</TableCell>
                                    <TableCell>الحالةُ</TableCell>
                                    <TableCell align="right"> </TableCell>
                                </TableRow>
                            </TableHead>
                            <TableBody>
                                {rows.map((row) => (
                                    <TableRow key={row.renewalId} hover>
                                        <TableCell>
                                            <Box sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                {new Date(row.renewedAt).toLocaleString('ar-EG')}
                                            </Box>
                                            <Typography variant="caption" color="text.secondary" display="block">
                                                {row.performedBy || 'بلا اسمٍ'} · {day(row.currentEndDate)}
                                            </Typography>
                                        </TableCell>
                                        <TableCell>{day(row.restoredEndDate)}</TableCell>
                                        <TableCell>
                                            {row.restoredPlanName || row.currentPlanName || '—'}
                                            {row.daysAdded ? ` (+${row.daysAdded} يومًا)` : ''}
                                        </TableCell>
                                        <TableCell>
                                            {row.amount ? priced(row.amount, row.currency) : 'بلا قبضٍ'}
                                            {row.invoiceNumber && (
                                                <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr' }}>
                                                    {row.invoiceNumber}
                                                </Typography>
                                            )}
                                        </TableCell>
                                        <TableCell>
                                            <Chip size="small"
                                                label={row.status === 'Undone' ? 'متراجَعٌ عنهُ' : 'حيٌّ'}
                                                color={row.status === 'Undone' ? 'default' : 'success'} />
                                            {row.status === 'Undone' && row.undoneBy && (
                                                <Typography variant="caption" color="text.secondary" display="block">
                                                    {row.undoneBy}
                                                </Typography>
                                            )}
                                        </TableCell>
                                        <TableCell align="right">
                                            <Button size="small" startIcon={<UndoIcon />}
                                                disabled={busy !== '' || row.status === 'Undone'}
                                                onClick={() => openPreview(row)}>
                                                معاينةٌ
                                            </Button>
                                        </TableCell>
                                    </TableRow>
                                ))}
                            </TableBody>
                        </Table>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={closeAll}>إغلاق</Button>
                </DialogActions>
            </Dialog>

            <Dialog open={!!preview} onClose={() => setPreview(null)} fullWidth maxWidth="sm">
                <DialogTitle>التراجعُ عن التجديدِ #{preview?.renewalId}</DialogTitle>
                <DialogContent dividers>
                    <InlineError message={error} onClear={() => setError('')} />
                    {preview && (
                        <>
                            <Alert severity={preview.canUndo ? 'warning' : 'error'} sx={{ mb: 2 }}>
                                {preview.canUndo
                                    ? 'المعاينةُ سليمةٌ: التنفيذُ يحذفُ فاتورةً، ويردُّ قبضاً بقيدٍ معاكسٍ، ويرجّعُ البطاقةَ.'
                                    : 'لا يمكنُ الرجوعُ عن هذا التجديدِ.'}
                            </Alert>
                            {preview.blockers.map((b) => (
                                <Typography key={b} variant="body2" color="error.main">• {b}</Typography>
                            ))}
                            <Divider sx={{ my: 2 }} />
                            <Stack spacing={0.5}>
                                <Typography variant="body2">
                                    يرجعُ تاريخُ القطعِ من {day(preview.currentEndDate)} إلى {day(preview.restoredEndDate)}.
                                </Typography>
                                <Typography variant="body2">
                                    الباقةُ: {preview.currentPlanName || '—'} ← {preview.restoredPlanName || 'باقتُها القديمةِ'}.
                                </Typography>
                                <Typography variant="body2">
                                    {preview.amount
                                        ? `${priced(preview.amount, preview.currency)} في ${preview.cashBoxName || 'الصندوقِ'}`
                                        : 'بلا قبضٍ في هذا التجديدِ'}
                                    {preview.invoiceNumber ? ` — فاتورةُ ${preview.invoiceNumber} تُمحى ودفعَتُها.` : ''}
                                </Typography>
                            </Stack>
                            {preview.notes.map((n) => (
                                <Typography key={n} variant="caption" color="text.secondary" display="block">· {n}</Typography>
                            ))}
                            <TextField fullWidth multiline minRows={2} sx={{ mt: 2 }}
                                label="سببُ التراجعِ"
                                helperText="يُكتبُ في السجلِّ وفي صفحةِ الاشتراكِ: «تجديدٌ بالخطأِ»، «بدّلَ الباقةَ»، ونحوَ ذلكَ."
                                value={reason}
                                onChange={(e) => setReason(e.target.value)} />
                        </>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setPreview(null)}>رجوعٌ</Button>
                    <Button color="error" variant="contained" startIcon={busy === 'undo' ? <CircularProgress size={18} color="inherit" /> : <UndoIcon />}
                        disabled={!preview?.canUndo || busy !== '' || reason.trim().length === 0}
                        onClick={applyUndo}>
                        تراجعٌ نهائيٌّ
                    </Button>
                </DialogActions>
            </Dialog>
        </>
    );
}
