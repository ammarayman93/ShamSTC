import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent,
    DialogTitle, Divider, Grid, IconButton, MenuItem, Paper, Select, Stack, Table,
    TableBody, TableCell, TableContainer, TableHead, TableRow, TextField, Tooltip,
    Typography, alpha, useTheme,
} from '@mui/material';
import {
    Add as AddIcon, Delete as DeleteIcon, ExpandLess, ExpandMore,
    Print as PrintIcon, Refresh as RefreshIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { printNode, type PaperWidth } from '../services/printing';

interface EntryLine {
    accountCode: string;
    accountName: string;
    debit: number;
    credit: number;
}

interface JournalEntry {
    id: number;
    referenceNumber?: string;
    date: string;
    description?: string;
    createdBy?: string;
    lines: EntryLine[];
}

interface AccountOption {
    id: number;
    code: string;
    name: string;
    type: string;
    isActive: boolean;
    isPostable: boolean;
}

const money = (v: unknown) => Number(v ?? 0).toLocaleString('en-US', {
    minimumFractionDigits: 2, maximumFractionDigits: 2,
});

const fmtDate = (v?: string) => {
    if (!v) return '—';
    const d = new Date(v);
    return Number.isNaN(d.getTime()) ? v : d.toLocaleDateString('en-GB');
};

const toInputDate = (d: Date) => {
    const pad = (n: number) => String(n).padStart(2, '0');
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
};

const sum = (lines: EntryLine[], side: 'debit' | 'credit') =>
    lines.reduce((t, l) => t + Number(l[side] ?? 0), 0);

export default function Journal() {
    const theme = useTheme();
    const today = new Date();

    const [from, setFrom] = useState(() => toInputDate(new Date(today.getFullYear(), today.getMonth(), 1)));
    const [to, setTo] = useState(() => toInputDate(today));
    const [limit, setLimit] = useState(200);
    const [entries, setEntries] = useState<JournalEntry[]>([]);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [open, setOpen] = useState<Record<number, boolean>>({});
    const [dialog, setDialog] = useState(false);

    const load = useCallback(async () => {
        setLoading(true);
        setError('');
        try {
            const res = await api.get('/accounting/journal-entries', {
                params: { from: from || undefined, to: to || undefined, take: limit },
            });
            setEntries(res?.data?.data ?? []);
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل تحميل القيود');
        } finally {
            setLoading(false);
        }
    }, [from, to, limit]);

    useEffect(() => { load(); }, [load]);

    const totals = useMemo(() => {
        let debit = 0, credit = 0;
        entries.forEach((e) => { debit += sum(e.lines, 'debit'); credit += sum(e.lines, 'credit'); });
        return { debit, credit };
    }, [entries]);

    const bodyRef = useRef<HTMLDivElement>(null);

    // السقف `take` يقطع الأحدثَ فقط، فإن بلغته القيود أُعلن ذلك في رأس الورقة كي لا تُقرأ دفعةٌ ناقصة كأنها كلُّ الفترة.
    const handlePrint = (width: PaperWidth) => {
        if (!bodyRef.current) return;
        const cut = entries.length >= limit;
        const header = `<div class="doc-head">
            <div><div class="doc-brand">SHAM TECH</div><div class="doc-sub">دفتر اليومية</div></div>
            <div class="doc-sub" style="text-align:left">${new Date().toLocaleString('ar-EG')}<br>
            الفترة: ${from || 'البداية'} – ${to || 'اليوم'}<br>
            ${entries.length} قيداً — مدين ${money(totals.debit)} / دائن ${money(totals.credit)}
            ${cut ? `<br>يُطبع ما على الشاشة فقط (أحدث ${limit} قيداً)` : ''}</div>
          </div>`;
        printNode(bodyRef.current, width, header);
    };

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }} ref={bodyRef}>
            <Stack direction="row" alignItems="center" spacing={1.5} className="no-print"
                sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <Typography variant="h4" sx={{ fontWeight: 700 }}>دفتر اليومية</Typography>
                <Chip size="small" label={`${entries.length} قيداً`} />
                <Chip
                    size="small" variant="outlined"
                    label={`مدين ${money(totals.debit)} / دائن ${money(totals.credit)}`}
                    sx={{
                        fontWeight: 700,
                        color: Math.abs(totals.debit - totals.credit) < 0.01 ? theme.palette.success.main : theme.palette.error.main,
                    }}
                />
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" variant="contained" startIcon={<AddIcon />} onClick={() => setDialog(true)}>
                    قيد يدوي
                </Button>
                <Button size="small" variant="outlined" startIcon={<PrintIcon />} onClick={() => handlePrint('a4')}
                    disabled={loading}>
                    طباعة A4
                </Button>
                <Button size="small" startIcon={<RefreshIcon />} onClick={load} disabled={loading}>تحديث</Button>
            </Stack>

            {error && <Alert severity="error" className="no-print" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}

            <Paper variant="outlined" className="no-print" sx={{ p: 1.5, mb: 2 }}>
                <Grid container spacing={1.5} alignItems="center">
                    <Grid item xs={6} md={3}>
                        <TextField
                            label="من تاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }} value={from}
                            onChange={(e) => setFrom(e.target.value)}
                        />
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField
                            label="إلى تاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }} value={to}
                            onChange={(e) => setTo(e.target.value)}
                        />
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <TextField
                            select size="small" fullWidth label="عدد القيود" value={limit}
                            onChange={(e) => setLimit(Number(e.target.value))}
                        >
                            {[50, 100, 200, 500].map((n) => (
                                <MenuItem key={n} value={n}>{n} (الأحدث)</MenuItem>
                            ))}
                        </TextField>
                    </Grid>
                    <Grid item xs={6} md={3}>
                        <Typography variant="caption" color="text.secondary" display="block">
                            القيد المرحّل لا يُعدَّل ولا يُحذف من هذه الشاشة — التصحيح بقيد عكسي.
                        </Typography>
                    </Grid>
                </Grid>
            </Paper>

            <TableContainer component={Paper} variant="outlined">
                {loading ? (
                    <Box sx={{ p: 6, display: 'flex', justifyContent: 'center' }}><CircularProgress /></Box>
                ) : (
                    <Table size="small" stickyHeader>
                        <TableHead>
                            <TableRow>
                                <TableCell sx={{ width: 46 }} />
                                <TableCell sx={{ width: 110 }}>التاريخ</TableCell>
                                <TableCell sx={{ width: 210 }}>المرجع</TableCell>
                                <TableCell>البيان</TableCell>
                                <TableCell sx={{ width: 120 }}>أنشئه</TableCell>
                                <TableCell align="right" sx={{ width: 130 }}>مدين</TableCell>
                                <TableCell align="right" sx={{ width: 130 }}>دائن</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {entries.length === 0 && (
                                <TableRow>
                                    <TableCell colSpan={7}>
                                        <Typography variant="body2" color="text.secondary" sx={{ py: 3 }} align="center">
                                            لا قيود في هذه الفترة
                                        </Typography>
                                    </TableCell>
                                </TableRow>
                            )}
                            {entries.map((e) => {
                                const expanded = !!open[e.id];
                                return (
                                    <Fragment key={e.id}>
                                        <TableRow hover onClick={() => setOpen((p) => ({ ...p, [e.id]: !p[e.id] }))}
                                            sx={{ cursor: 'pointer' }}>
                                            <TableCell>
                                                {expanded ? <ExpandLess fontSize="small" /> : <ExpandMore fontSize="small" />}
                                            </TableCell>
                                            <TableCell>{fmtDate(e.date)}</TableCell>
                                            <TableCell>
                                                <Typography variant="body2" fontFamily="monospace"
                                                    sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                    {e.referenceNumber || '—'}
                                                </Typography>
                                            </TableCell>
                                            <TableCell>{e.description || '—'}</TableCell>
                                            <TableCell>
                                                <Typography variant="caption" sx={{ direction: 'ltr' }}>
                                                    {e.createdBy || '—'}
                                                </Typography>
                                            </TableCell>
                                            <TableCell align="right">{money(sum(e.lines, 'debit'))}</TableCell>
                                            <TableCell align="right">{money(sum(e.lines, 'credit'))}</TableCell>
                                        </TableRow>
                                        {expanded && (
                                            <TableRow>
                                                <TableCell colSpan={7} sx={{ p: 0, bgcolor: alpha(theme.palette.grey[500], 0.06) }}>
                                                    <Table size="small">
                                                        <TableHead>
                                                            <TableRow>
                                                                <TableCell sx={{ width: 110 }}>الكود</TableCell>
                                                                <TableCell>الحساب</TableCell>
                                                                <TableCell align="right" sx={{ width: 150 }}>مدين</TableCell>
                                                                <TableCell align="right" sx={{ width: 150 }}>دائن</TableCell>
                                                            </TableRow>
                                                        </TableHead>
                                                        <TableBody>
                                                            {(e.lines ?? []).map((l, i) => (
                                                                <TableRow key={i}>
                                                                    <TableCell>
                                                                        <Typography variant="body2" fontFamily="monospace"
                                                                            sx={{ direction: 'ltr', textAlign: 'right' }}>
                                                                            {l.accountCode}
                                                                        </Typography>
                                                                    </TableCell>
                                                                    <TableCell>{l.accountName}</TableCell>
                                                                    <TableCell align="right">{l.debit ? money(l.debit) : '—'}</TableCell>
                                                                    <TableCell align="right">{l.credit ? money(l.credit) : '—'}</TableCell>
                                                                </TableRow>
                                                            ))}
                                                        </TableBody>
                                                    </Table>
                                                </TableCell>
                                            </TableRow>
                                        )}
                                    </Fragment>
                                );
                            })}
                        </TableBody>
                    </Table>
                )}
            </TableContainer>

            <PostEntryDialog
                open={dialog}
                onClose={() => setDialog(false)}
                onPosted={() => { setDialog(false); load(); }}
            />
        </Box>
    );
}

interface DraftLine {
    account: string;
    debit: string;
    credit: string;
}

const emptyLine = (): DraftLine => ({ account: '', debit: '', credit: '' });

function PostEntryDialog({ open, onClose, onPosted }: {
    open: boolean; onClose: () => void; onPosted: () => void;
}) {
    const [accounts, setAccounts] = useState<AccountOption[]>([]);
    const [date, setDate] = useState(() => toInputDate(new Date()));
    const [description, setDescription] = useState('');
    const [reference, setReference] = useState('');
    const [lines, setLines] = useState<DraftLine[]>([emptyLine(), emptyLine()]);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [ok, setOk] = useState('');

    useEffect(() => {
        if (!open) return;
        api.get('/accounting/accounts')
            // شجرةُ الحساباتِ هي ما يمنعُ قيداً غيرَ متوازنٍ: فراغُها من رحلةٍ ساقطةٍ
            // يتركُ الموظفَ يختارُ حساباً من ذاكرتِهِ، وقد يكتبُ رصيداً في غيرَ محلِّه.
            .then((res) => {
                setAccounts((res?.data?.data ?? [])
                    .filter((a: AccountOption) => a.isActive && a.isPostable));
                noteRead('حسابات دفتر الأستاذ');
            })
            .catch((err) => { noteUnread('حسابات دفتر الأستاذ', err); setAccounts([]); });
    }, [open]);

    const reset = () => {
        setDate(toInputDate(new Date()));
        setDescription('');
        setReference('');
        setLines([emptyLine(), emptyLine()]);
        setError(''); setOk('');
    };

    const debit = lines.reduce((t, l) => t + (Number(l.debit) || 0), 0);
    const credit = lines.reduce((t, l) => t + (Number(l.credit) || 0), 0);
    const diff = Math.round((debit - credit) * 100) / 100;
    const filled = lines.filter((l) => l.account && ((Number(l.debit) || 0) > 0 || (Number(l.credit) || 0) > 0));
    const ready = filled.length >= 2 && Math.abs(diff) < 0.01 && debit > 0;

    const setLine = (i: number, patch: Partial<DraftLine>) =>
        setLines((prev) => prev.map((l, idx) => (idx === i ? { ...l, ...patch } : l)));

    const submit = async () => {
        setBusy(true);
        setError('');
        try {
            const debits: Record<string, number> = {};
            const credits: Record<string, number> = {};
            filled.forEach((l) => {
                const d = Number(l.debit) || 0, c = Number(l.credit) || 0;
                if (d > 0) debits[l.account] = (debits[l.account] || 0) + d;
                if (c > 0) credits[l.account] = (credits[l.account] || 0) + c;
            });
            const res = await api.post('/accounting/journal-entries', {
                description: description || 'قيد يدوي',
                date, debits, credits,
                referenceNumber: reference.trim() || undefined,
            });
            setOk(res?.data?.message || 'تم الترحيل');
            setTimeout(onPosted, 900);
            reset();
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل ترحيل القيد');
        } finally {
            setBusy(false);
        }
    };

    return (
        <Dialog open={open} onClose={busy ? undefined : onClose} fullWidth maxWidth="md">
            <DialogTitle fontWeight={800}>قيد يومية يدوي</DialogTitle>
            <DialogContent dividers>
                {error && <Alert severity="error" sx={{ mb: 1.5 }} onClose={() => setError('')}>{error}</Alert>}
                {ok && <Alert severity="success" sx={{ mb: 1.5 }}>{ok}</Alert>}
                <Grid container spacing={1.5} sx={{ mb: 1.5 }}>
                    <Grid item xs={12} md={3}>
                        <TextField label="التاريخ" type="date" size="small" fullWidth
                            InputLabelProps={{ shrink: true }} value={date}
                            onChange={(e) => setDate(e.target.value)} />
                    </Grid>
                    <Grid item xs={12} md={5}>
                        <TextField label="البيان" size="small" fullWidth value={description}
                            onChange={(e) => setDescription(e.target.value)}
                            placeholder="مثال: تسوية صندوق الدولار" />
                    </Grid>
                    <Grid item xs={12} md={4}>
                        <Tooltip title="اختياري: رقم الوثيقة الورقية. المرجع المكرّر مرفوض، فإعادة الحفظ لا تضيف قيداً.">
                            <TextField label="مرجع القيد" size="small" fullWidth value={reference}
                                inputProps={{ maxLength: 40 }}
                                onChange={(e) => setReference(e.target.value)}
                                placeholder="مثال: INV-2026-014" />
                        </Tooltip>
                    </Grid>
                </Grid>

                {lines.map((l, i) => (
                    <Grid container spacing={1} key={i} alignItems="center" sx={{ mb: 0.75 }}>
                        <Grid item xs={12} md={5}>
                            <Select
                                size="small" fullWidth displayEmpty value={l.account}
                                onChange={(e) => setLine(i, { account: e.target.value })}
                                renderValue={(v) => v
                                    ? `${v} — ${accounts.find((a) => a.code === v)?.name || ''}`
                                    : 'اختر الحساب'}
                            >
                                {accounts.map((a) => (
                                    <MenuItem key={a.code} value={a.code}>{a.code} — {a.name}</MenuItem>
                                ))}
                            </Select>
                        </Grid>
                        <Grid item xs={5} md={3}>
                            <TextField size="small" fullWidth type="number" label="مدين" value={l.debit}
                                inputProps={{ min: 0, step: '0.01' }}
                                onChange={(e) => setLine(i, { debit: e.target.value, credit: e.target.value ? '' : l.credit })} />
                        </Grid>
                        <Grid item xs={5} md={3}>
                            <TextField size="small" fullWidth type="number" label="دائن" value={l.credit}
                                inputProps={{ min: 0, step: '0.01' }}
                                onChange={(e) => setLine(i, { credit: e.target.value, debit: e.target.value ? '' : l.debit })} />
                        </Grid>
                        <Grid item xs={2} md={1} sx={{ display: 'flex', justifyContent: 'center' }}>
                            <Tooltip title="حذف السطر">
                                <Box component="span" sx={{ display: 'inline-flex' }}>
                                    <IconButton size="small" disabled={lines.length <= 2}
                                        onClick={() => setLines((p) => p.filter((_, idx) => idx !== i))}>
                                        <DeleteIcon fontSize="small" />
                                    </IconButton>
                                </Box>
                            </Tooltip>
                        </Grid>
                    </Grid>
                ))}

                <Button size="small" startIcon={<AddIcon />} onClick={() => setLines((p) => [...p, emptyLine()])}>
                    سطر آخر
                </Button>

                <Divider sx={{ my: 1.5 }} />
                <Stack direction="row" spacing={2} alignItems="center" flexWrap="wrap" useFlexGap>
                    <Typography variant="body2">مدين: <b>{money(debit)}</b></Typography>
                    <Typography variant="body2">دائن: <b>{money(credit)}</b></Typography>
                    <Chip
                        size="small"
                        color={Math.abs(diff) < 0.01 ? 'success' : 'error'}
                        label={Math.abs(diff) < 0.01 ? 'متوازن' : `فرق ${money(diff)}`}
                    />
                </Stack>
            </DialogContent>
            <DialogActions>
                <Button onClick={onClose} disabled={busy}>إلغاء</Button>
                <Button variant="contained" onClick={submit} disabled={!ready || busy}>
                    {busy ? <CircularProgress size={18} /> : 'ترحيل القيد'}
                </Button>
            </DialogActions>
        </Dialog>
    );
}
