import { useEffect, useState } from 'react';
import {
    Alert, Box, Button, Chip, Dialog, DialogActions, DialogContent, DialogTitle,
    Grid, TextField, Typography,
} from '@mui/material';
import api from '../services/api';

// الصيغ التي يفهمها MikroTik-Rate-Limit حرفياً؛ الحدّ الأعلى يبقى مفتوحاً للكتابة
// اليدوية لأن الباقات غير مقيّدة بقائمة.
const PRESETS = ['5M/5M', '10M/10M', '15M/15M', '20M/20M', '25M/25M', '30M/30M', '50M/50M'];

interface Props {
    open: boolean;
    onClose: () => void;
    client: { id: number; fullName?: string; username?: string; currentRate?: string } | null;
    onDone?: (message: string) => void;
}

export default function SpeedBoostDialog({ open, onClose, client, onDone }: Props) {
    const [speed, setSpeed] = useState('');
    const [days, setDays] = useState('7');
    const [amount, setAmount] = useState('');
    const [notes, setNotes] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');

    useEffect(() => {
        if (!open) return;
        setSpeed(''); setDays('7'); setAmount(''); setNotes(''); setError('');
    }, [open]);

    const submit = async () => {
        if (!client?.id) return;
        setBusy(true);
        setError('');
        try {
            const res = await api.post('/radius/speed-boost', {
                clientId: client.id,
                speed: speed.trim(),
                days: Number(days) || 0,
                amount: Number(amount) || 0,
                notes: notes.trim() || null,
            });
            onDone?.(res?.data?.message || 'تم رفع السرعة');
            onClose();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل رفع السرعة');
        } finally {
            setBusy(false);
        }
    };

    const paid = (Number(amount) || 0) > 0;

    return (
        <Dialog open={open} onClose={busy ? undefined : onClose} maxWidth="sm" fullWidth>
            <DialogTitle>رفع سرعة — {client?.fullName || client?.username}</DialogTitle>
            <DialogContent>
                <Typography variant="body2" color="text.secondary" gutterBottom>
                    الحدّ الحالي: {client?.currentRate || 'غير معروف'} — يُكتب الحدّ الجديد في radreply،
                    ولا يسري على جلسةٍ قائمة إلا بعد إعادة اتصال أو فصل من لوحة الجلسات.
                </Typography>

                <Box display="flex" gap={0.75} flexWrap="wrap" sx={{ my: 1.5 }}>
                    {PRESETS.map((p) => (
                        <Chip key={p} size="small" label={p} color={speed === p ? 'primary' : 'default'}
                            variant={speed === p ? 'filled' : 'outlined'} onClick={() => setSpeed(p)} />
                    ))}
                </Box>

                <Grid container spacing={2}>
                    <Grid item xs={12}>
                        <TextField fullWidth size="small" label="السرعة الجديدة" placeholder="مثال: 25M/25M أو 30M"
                            value={speed} onChange={(e) => setSpeed(e.target.value)} autoFocus
                            helperText="صيغة M/K/G للرفع والتنزيل، أو رقمٌ واحد للسرعتين" />
                    </Grid>
                    <Grid item xs={6}>
                        <TextField fullWidth size="small" type="number" label="المدة (يوم)" value={days}
                            inputProps={{ min: 1, max: 365 }}
                            onChange={(e) => setDays(e.target.value)} />
                    </Grid>
                    <Grid item xs={6}>
                        <TextField fullWidth size="small" type="number" label="المبلغ (ل.س)" value={amount}
                            inputProps={{ min: 0, step: 100 }}
                            helperText={paid ? 'تُفتح فاتورة ودَفعة في صندوق التفعيلات' : 'صفراً = هدية بلا فاتورة'}
                            onChange={(e) => setAmount(e.target.value)} />
                    </Grid>
                    <Grid item xs={12}>
                        <TextField fullWidth size="small" multiline minRows={2} label="ملاحظة" value={notes}
                            inputProps={{ maxLength: 400 }}
                            placeholder="اسم من باع، أو سبب الهبة"
                            onChange={(e) => setNotes(e.target.value)} />
                    </Grid>
                </Grid>

                {error && <Alert severity="error" sx={{ mt: 2 }}>{error}</Alert>}
            </DialogContent>
            <DialogActions>
                <Button onClick={onClose} disabled={busy}>إلغاء</Button>
                <Button variant="contained" onClick={submit} disabled={busy || !speed.trim()}>
                    {busy ? 'جارٍ التنفيذ…' : 'رفع السرعة'}
                </Button>
            </DialogActions>
        </Dialog>
    );
}
