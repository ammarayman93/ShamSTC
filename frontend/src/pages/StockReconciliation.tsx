import { useCallback, useEffect, useMemo, useState, type ChangeEvent } from 'react';
import {
  Box, Typography, Paper, Grid, Button, TextField, MenuItem, Alert, Chip, IconButton,
  Tooltip, Table, TableHead, TableRow, TableCell, TableBody, Dialog, DialogTitle,
  DialogContent, DialogActions, CircularProgress, Switch, FormControlLabel, LinearProgress,
} from '@mui/material';
import {
  Refresh as RefreshIcon, RuleFolder as TrailIcon, Check as SettleIcon,
  WarningAmber as GapIcon, Assignment as SheetIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { localDay } from '../services/localDate';
import { useAuth } from '../context/AuthContext';

// اللوحةُ تُقرَأُ ولا تُصلِحُ: كلُّ رقمٍ فيها من مصدرِهِ — السجلُّ من الحركاتِ، والرفُّ من
// صفِّ المخزونِ على الساعةِ نفسِها، والورقةُ من جردٍ معتمدٍ لا من بطاقةٍ عدَّلَها أحدٌ.
// المنفذُ الوحيدُ للكتابةِ سطرٌ واحدٌ بسببٍ مسمّى، فلا «اعتمادُ الكلِّ» هنا لأنَّ رقماً
// صحيحاً واحداً تحتَ ذلكَ الزرِّ يخبّئُ مئةَ رفٍّ لم يسألْها أحدٌ.

interface SettleRow {
  productId: number;
  code?: string | null;
  name: string;
  unit?: string | null;
  warehouseId: number;
  warehouseName?: string | null;
  ledgerQuantity: number;
  shelfQuantity: number;
  cardQuantity: number;
  countedQuantity?: number | null;
  countDate?: string | null;
  countDocumentNumber?: string | null;
  ledgerAtSheetDate?: number | null;
  shelfLedgerGap: number;
  sheetLedgerGap: number;
  unattributedImport: boolean;
  costConfidence?: string | null;
  cause: string;
  actionable: boolean;
}

interface Board {
  asOf: string;
  rows: SettleRow[];
  gappedRows: number;
  unexplainedRows: number;
  unattributedRows: number;
  countedRows: number;
  gapUnits: number;
  capReached: boolean;
}

interface TrailDay {
  date: string;
  inQty: number;
  outQty: number;
  closing: number;
}

interface Trail {
  openingQuantity: number;
  openingDate: string;
  openingSource?: string | null;
  closingQuantity: number;
  days: TrailDay[];
}

interface DraftLine {
  productId: number;
  code?: string | null;
  name: string;
  warehouseId: number;
  warehouseName?: string | null;
  /** null = لم تُعَدَّ (لا رقمَ عندَ صاحبِ الورقةِ)، و0 = عُدَّ فوُجِدَ فارغًا. */
  countedQuantity: number | null;
  shelfQuantity: number;
  movementCount: number;
  unitCost?: number | null;
  costSource?: string | null;
  sourceVerified: boolean;
  rejectionReason?: string | null;
}

interface Draft {
  countDate: string;
  sourceReference?: string | null;
  lines: DraftLine[];
  verifiedLines: number;
  unverifiedLines: number;
  unpricedLines: number;
  uncountedLines: number;
  totalUnits: number;
  fileRows: number;
  fileApplied: number;
  fileNotes: string[];
}

const CERTAINTY: Record<string, { label: string; color: 'success' | 'warning' | 'default' }> = {
  Confirmed: { label: 'ثمنٌ مؤكدٌ', color: 'success' },
  Estimated: { label: 'ثمنٌ تقديريٌ', color: 'warning' },
  Unknown: { label: 'ثمنٌ مجهولٌ', color: 'default' },
};

const emptyBoard: Board = {
  asOf: '', rows: [], gappedRows: 0, unexplainedRows: 0, unattributedRows: 0, countedRows: 0,
  gapUnits: 0, capReached: false,
};

const num = (v: number | null | undefined) =>
  v == null ? '—' : Number(v).toLocaleString('en-US', { maximumFractionDigits: 3 });

/** ثلاثُ خانٍ كما يقيسُ المخزونُ: جمعُ رقمَينِ قدَّمهما JSON يُنتِجُ عُشرًا متكرّرًا في
 *  الخانةِ الحادي عشرةِ، فلا يُعقَلُ أن يدخلَ حقلَ الكمّيَةِ رقمًا لا يقرَأُهُ بشرٌ. */
const round = (v: number) => Math.round(v * 1000) / 1000;

/** الفروقةُ تُعرَضُ بلاصةِها: صفرٌ رماديٌّ لا يخدعُ الناظرَ، ورقمٌ أحمرُ حيثُ يطلبُ القرارُ. */
function GapCell({ value }: { value: number }) {
  if (!value) return <Typography variant="body2" color="text.secondary">—</Typography>;
  return <Chip size="small" color="error" variant="outlined" label={value > 0 ? `+${num(value)}` : num(value)} />;
}

export default function StockReconciliation() {
  const { isAdmin, hasPermission } = useAuth();
  const canSettle = isAdmin || hasPermission('stock.adjust');

  const [asOf, setAsOf] = useState(localDay());
  const [board, setBoard] = useState<Board>(emptyBoard);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');
  const [search, setSearch] = useState('');
  const [onlyGaps, setOnlyGaps] = useState(true);
  const [unpriced, setUnpriced] = useState(0);

  const [target, setTarget] = useState<SettleRow | null>(null);
  const [counted, setCounted] = useState('');
  const [reason, setReason] = useState('');
  const [saving, setSaving] = useState(false);
  const [journalNote, setJournalNote] = useState('');

  const [trail, setTrail] = useState<{ row: SettleRow; data?: Trail } | null>(null);

  const [sheetDate, setSheetDate] = useState('');
  const [sheetSource, setSheetSource] = useState('');
  const [draft, setDraft] = useState<Draft | null>(null);
  const [draftBusy, setDraftBusy] = useState(false);
  // توقيعٌ صريحٌ بعدَ الإعلانِ: ورقةٌ فيها أسطرٌ لم تُعَدَّ لا تُوقَّعُ بضغطةٍ واحدةٍ.
  const [confirmSigned, setConfirmSigned] = useState(false);

  const isToday = asOf === localDay();

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await api.get('/stock/settlement/differences', { params: { asOf } });
      const d = res.data?.data ?? {};
      setBoard({
        asOf: d.asOf ?? asOf,
        rows: Array.isArray(d.rows) ? d.rows : [],
        gappedRows: d.gappedRows ?? 0,
        unexplainedRows: d.unexplainedRows ?? 0,
        unattributedRows: d.unattributedRows ?? 0,
        countedRows: d.countedRows ?? 0,
        gapUnits: d.gapUnits ?? 0,
        capReached: !!d.capReached,
      });
      noteRead('مطابقة الجرد');
      const gaps = await api.get('/stock/settlement/cost-gaps');
      setUnpriced(Array.isArray(gaps.data?.data) ? gaps.data.data.length : 0);
    } catch (e: any) {
      noteUnread('مطابقة الجرد', e);
      setError(e.response?.data?.message || 'تعذّرت قراءة لوحة المطابقة');
      setBoard(emptyBoard);
    } finally {
      setLoading(false);
    }
  }, [asOf]);

  useEffect(() => { load(); }, [load]);

  useEffect(() => {
    if (!success) return;
    const t = setTimeout(() => setSuccess(''), 6000);
    return () => clearTimeout(t);
  }, [success]);

  // كلُّ مسٍّ للورقةِ يُسقطُ التوقيعَ السابقَ: ما وُطِّنَ عليهِ لا يُوقَّعُ عليهِ بعدَ أن تغيَّرَ.
  useEffect(() => { setConfirmSigned(false); }, [draft]);

  const rows = useMemo(() => {
    const s = search.trim();
    return board.rows
      .filter((r) => !onlyGaps || r.shelfLedgerGap !== 0 || r.sheetLedgerGap !== 0 || r.unattributedImport)
      .filter((r) => !s || (r.code || '').includes(s) || (r.name || '').includes(s));
  }, [board.rows, onlyGaps, search]);

  const openSettle = (row: SettleRow) => {
    setTarget(row);
    // الرقمُ المبدئيُّ من الورقةِ لا من الرفِّ: الورقةُ وما تحرَّكَ بعدَها تُنتِجُ ما يستحقُّ
    // أنْ يقرَأَهُ الرفُّ اليومَ، والشاشةُ تقترحُهُ ولا تُقنِعُ صاحبَها بهِ — القلمُ لهُ.
    setCounted(row.ledgerAtSheetDate == null
      ? '' : String(round(row.shelfQuantity + row.sheetLedgerGap)));
    setReason(row.countDocumentNumber ? `تسويةٌ على ورقةِ جردٍ ${row.countDocumentNumber}` : '');
    setJournalNote('');
  };

  const submit = async () => {
    if (!target) return;
    const quantity = Number(counted);
    if (counted.trim() === '' || Number.isNaN(quantity) || quantity < 0) {
      setError('لا تُغلَقُ فروقةٌ بكمّيَةٍ غيرِ مقروءةٍ');
      return;
    }
    if (!reason.trim()) {
      setError('لا تُغلَقُ فروقةٌ بلا سببٍ مسمّى: رقمُ ورقةِ الجردِ أو المستندِ');
      return;
    }
    setSaving(true);
    setError('');
    try {
      const res = await api.post('/stock/settlement/settle', {
        productId: target.productId,
        warehouseId: target.warehouseId,
        countedQuantity: quantity,
        reason: reason.trim(),
      });
      const d = res.data?.data ?? {};
      // الحركةُ والقيدُ شيءٌ واحدٌ عندَ الميزانِ: رفٌّ تحرَّكَ وبلا قيدٍ لا يُعلَنُ نجاحاً
      // أخضرَ، بل تُسمَّى اليدُ الناقصةُ وتُطلَبُ. والسببُ يُقرَأُ من الدفترِ لا من الشاشةِ:
      // «ثمنٌ غيرُ مُدوَّنٍ» علاجُهُ إدخالُ التكلفةِ، و«عملةٌ بلا سعرٍ موثَّقٍ» علاجُهُ
      // تسجيلُ سعرِ صرفٍ بتاريخٍ ومصدرٍ — فرضُ واحدٍ منهما على الآخرِ يدٌ تُخطِئُ العلاجَ.
      setJournalNote(
        d?.journalStatus && d.journalStatus !== 'Posted'
          ? (d.journalReason
              ? `الرفُّ تحرَّكَ والقيدُ معلَّقٌ: ${d.journalReason}`
              : d.journalStatus === 'Skipped'
                  ? 'الرفُّ تحرَّكَ والقيدُ معلَّقٌ: لا ثمنَ مُدوَّنًا على البطاقةِ، فلا رقمَ يُختلَعُ للدفترِ — أدخلِ التكلفةَ ثم أعدِ التسويةَ.'
                  : 'الرفُّ تحرَّكَ والقيدُ لم يُرحَّلْ: الحركةُ نافذةٌ والدفترُ لا يعلمُ — راجِعْ دليلَ الحساباتِ.')
          : '');
      setSuccess(d.message || res.data?.message || 'كُتِبَتِ الحركةُ في السجلِّ');
      setTarget(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'رُفِضَتِ التسويةُ');
    } finally {
      setSaving(false);
    }
  };

  const openTrail = async (row: SettleRow) => {
    setTrail({ row });
    try {
      const res = await api.get('/stock/settlement/trail', {
        params: { productId: row.productId, warehouseId: row.warehouseId, asOf },
      });
      const d = res.data?.data;
      setTrail((prev) => (prev && prev.row.productId === row.productId && prev.row.warehouseId === row.warehouseId
        ? { row, data: d } : prev));
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّر قراءة مسار الرصيد');
      setTrail(null);
    }
  };

  /** المسوّدةُ قراءةٌ لا تكتبُ: السجلُّ يُخبِرُ أيُّ رفٍّ يملكُ شاهدًا قبلَ أن يوقِّعَ أحدٌ. */
  const mapDraft = (d: any, countDate: string, sourceReference: string): Draft => ({
    countDate: d.countDate ?? countDate,
    sourceReference: d.sourceReference ?? sourceReference,
    lines: Array.isArray(d.lines) ? d.lines : [],
    verifiedLines: d.verifiedLines ?? 0,
    unverifiedLines: d.unverifiedLines ?? 0,
    unpricedLines: d.unpricedLines ?? 0,
    uncountedLines: d.uncountedLines ?? 0,
    totalUnits: d.totalUnits ?? 0,
    fileRows: d.fileRows ?? 0,
    fileApplied: d.fileApplied ?? 0,
    fileNotes: Array.isArray(d.fileNotes) ? d.fileNotes : [],
  });

  const readSheet = async () => {
    if (!sheetDate || !sheetSource.trim()) {
      setError('لا ورقةَ أساسٍ بلا يومِ عدٍّ ومصدرٍ مسمّى');
      return;
    }
    setDraftBusy(true);
    setError('');
    try {
      const res = await api.get('/stock/settlement/baseline/draft', {
        params: { countDate: sheetDate, sourceReference: sheetSource.trim() },
      });
      setDraft(mapDraft(res.data?.data ?? {}, sheetDate, sheetSource.trim()));
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّرت قراءة مسوّدة الورقة');
      setDraft(null);
    } finally {
      setDraftBusy(false);
    }
  };

  /** ملفُّ العدِّ يملأُ الرقمَ ولا يمنحُ الشهادةَ: المحرِّكُ يعايِنُ الورقةَ على الدفترِ
   *  ويُرجِعُ المسودّةَ نفسَها، فلا بابَ للملفِّ يغلقُ سطرًا ولا يُوقِّعُ ورقةً. */
  const readFile = async (event: ChangeEvent<HTMLInputElement>) => {
    const chosen = event.target.files && event.target.files[0];
    event.target.value = '';
    if (!chosen) return;
    if (!sheetDate || !sheetSource.trim()) {
      setError('لا ورقةَ أساسٍ بلا يومِ عدٍّ ومصدرٍ مسمّى');
      return;
    }
    setDraftBusy(true);
    setError('');
    try {
      const fd = new FormData();
      fd.append('file', chosen, chosen.name);
      const res = await api.post('/stock/settlement/baseline/sheet', fd, {
        params: { countDate: sheetDate, sourceReference: sheetSource.trim() },
        headers: { 'Content-Type': 'multipart/form-data' },
        timeout: 120000,
      });
      setDraft(mapDraft(res.data?.data ?? {}, sheetDate, sheetSource.trim()));
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّرت قراءة ملف العد');
    } finally {
      setDraftBusy(false);
    }
  };

  /** الخانةُ الفارغةُ «لم تُعَدَّ» لا «صفرٌ»: تفريغُ الرقمِ سحبٌ لقرارٍ لا كتابةُ قرارٍ،
   *  فلو انقلبَ الفراغُ عدًّا لنقصَ الرفُّ لأنَّ يدًا سهُتْ عن خانةٍ. */
  const editSheetLine = (line: DraftLine, value: string) => {
    setDraft((prev) => {
      if (!prev) return prev;
      const parsed = value.trim() === '' ? null : Number(value);
      return {
        ...prev,
        lines: prev.lines.map((l) => (l.productId === line.productId && l.warehouseId === line.warehouseId
          ? { ...l, countedQuantity: parsed == null || Number.isNaN(parsed) ? null : parsed } : l)),
      };
    });
  };

  /** S1 = الشاشةُ تُرسِلُ السطرَ فارغًا (لم تُعَدَّ) فترفضُ الخادمُ؛ S2 = لا سطرَ مَعْدودَ
   *  البتَّةَ، فلا تُوقَّعُ ورقةٌ كلُّها بلا رقمٍ. الصفرُ المكتوبُ يدًا حالةٌ ثالثةٌ تمرُّ. */
  const uncountedDraftLines = (d: Draft | null) =>
    (d ? d.lines.filter((l) => l.countedQuantity == null).length : 0);

  /** الاعتمادُ يرسلُ أرقامَ الورقةِ كما رآها صاحبُها، والمحرِّكُ يعيدُ شهادةَ المصدرِ من
   *  السجلِّ نفسِهِ: ما تُرسِلُهُ الشاشةُ دعوى، وما يقرَأُهُ الدفترُ هوَ الحُجّةُ. */
  const approveSheet = async () => {
    if (!draft) return;
    const left = uncountedDraftLines(draft);
    if (left > 0 && !confirmSigned) {
      setConfirmSigned(true);
      setError(`سطورٌ بلا عددٍ: ${left} — لن تدخلَ الورقةَ ولا تُمَسُّ رفوفُها. أضغِطِ الاعتمادَ مرّةً ثانيةً لتُوقِّعَ على هذا.`);
      return;
    }
    setDraftBusy(true);
    setError('');
    try {
      const res = await api.post('/stock/settlement/baseline/approve', {
        countDate: draft.countDate,
        sourceReference: draft.sourceReference,
        lines: draft.lines.map((l) => ({
          productId: l.productId, warehouseId: l.warehouseId, countedQuantity: l.countedQuantity,
        })),
      });
      setSuccess(res.data?.message || 'اُعتمدتِ الورقةُ ونُسبتْ حركاتُها');
      setDraft(null);
      load();
    } catch (e: any) {
      setError(e.response?.data?.message || 'رُفِضَ اعتمادُ الورقةِ');
    } finally {
      setDraftBusy(false);
    }
  };

  return (
    <Box>
      <Box display="flex" justifyContent="space-between" alignItems="center" mb={2}>
        <Box>
          <Typography variant="h4" fontWeight={700}>مطابقة الجرد</Typography>
          <Typography variant="body2" color="text.secondary">
            السجل والرف والورقة ثلاثة أرقام تُعرض كما هي: لا اعتماد جملي، ولا فروقة تُغلَق بلا سببٍ مسمّى.
          </Typography>
        </Box>
        <IconButton onClick={load}><RefreshIcon /></IconButton>
      </Box>

      {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
      {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}
      {journalNote && <Alert severity="warning" sx={{ mb: 2 }} onClose={() => setJournalNote('')}>{journalNote}</Alert>}

      <Paper sx={{ p: 2, mb: 2, borderRadius: 3 }}>
        <Grid container spacing={2} alignItems="center">
          <Grid item xs={12} sm={4} md={3}>
            <TextField fullWidth type="date" label="مساءُ يومِ المطابقةِ"
              InputLabelProps={{ shrink: true }} value={asOf}
              onChange={(e) => setAsOf(e.target.value)} />
          </Grid>
          <Grid item xs={12} sm={5} md={4}>
            <TextField fullWidth label="بحث بالمادةِ أو الرمزِ" value={search}
              onChange={(e) => setSearch(e.target.value)} />
          </Grid>
          <Grid item xs={6} md={3}>
            <FormControlLabel
              control={<Switch checked={onlyGaps} onChange={(e) => setOnlyGaps(e.target.checked)} />}
              label="الفروقاتُ فقط" />
          </Grid>
          <Grid item xs={6} md={2}>
            <Chip icon={<GapIcon />} color={board.gappedRows ? 'warning' : 'success'}
              label={`${board.gappedRows} سطراً عليه فروقةٌ`} />
          </Grid>
        </Grid>
      </Paper>

      {!isToday && (
        <Alert severity="info" sx={{ mb: 2 }}>
          القراءةُ بتاريخٍ ماضٍ للمراجعةِ لا للتصحيحِ: حركةُ اليومِ لا تُبدِّلُ ما وقَعَ في ذلكَ اليومِ،
          وفجوتُهُ تُغلَقُ بورقةِ عدٍّ بتاريخِها.
        </Alert>
      )}
      {board.unattributedRows > 0 && (
        <Alert severity="warning" sx={{ mb: 2 }}>
          {board.unattributedRows} سطراً عليها استيرادٌ دُخِلَ بعدَ يومِ العدِّ ولم يُنسَبْ إلى ورقتهِ:
          لا تُغلَقُ بحركةٍ ولا تُعدُّ مرّتينِ — تنتظرُ مطابقةً يدويّةً باسمِ الملفِّ وتاريخِهِ.
        </Alert>
      )}
      {board.unexplainedRows > 0 && (
        <Alert severity="warning" sx={{ mb: 2 }}>
          {board.unexplainedRows} رفّاً لا يُنتِجُهُ سجلُّه: رقمٌ دخلَ من خارجِ الدفترِ، ولا تسويةٌ تشرحُه —
          يحتاج توثيقَ مصدرٍ لا حركةً.
        </Alert>
      )}
      {unpriced > 0 && (
        <Alert severity="info" sx={{ mb: 2 }}>
          {unpriced} رفّاً بثمنٍ مجهولٍ: قيمتُهُ معلَّقةٌ ولا تُحسَبُ مجاناً، وربحُ العامِ لا يُوقَّعُ عليهِ.
        </Alert>
      )}
      {board.capReached && (
        <Alert severity="warning" sx={{ mb: 2 }}>
          السقفُ بلغَهُ العرضُ: السطورُ خلفَهُ لم تُقرَأْ فروقتُها، فضيّقِ النطاقَ أو التاريخَ.
        </Alert>
      )}

      <Paper sx={{ p: 2, mb: 2, borderRadius: 3 }}>
        <Box display="flex" gap={2} alignItems="flex-end" flexWrap="wrap">
          <Box flexGrow={1}>
            <Typography variant="subtitle2" fontWeight={700}>ورقةُ الأساسِ التاريخيَّةِ</Typography>
            <Typography variant="caption" color="text.secondary">
              يومُ الوقوفِ على الرفِّ غيرُ يومِ إدخالِ الملفِّ: بلا ورقةٍ يبقى كلُّ رصيدٍ رقمًا لا شاهدَ لهُ.
            </Typography>
          </Box>
          <TextField size="small" type="date" label="يومُ العدِّ" InputLabelProps={{ shrink: true }}
            value={sheetDate} onChange={(e) => setSheetDate(e.target.value)} />
          <TextField size="small" label="المصدرُ: ملفٌّ أو نسخةٌ احتياطيةٌ أو ورقةٌ موقَّعةٌ"
            value={sheetSource} onChange={(e) => setSheetSource(e.target.value)}
            sx={{ minWidth: 300 }} />
          <Button variant="outlined" startIcon={<SheetIcon />} onClick={readSheet} disabled={draftBusy}>
            اقرَأِ المسوّدةَ
          </Button>
          {canSettle && (
            <Box display="flex" flexDirection="column" gap={0.5}>
              <Typography variant="caption" color="text.secondary">
                ملفُّ الورقةِ: xlsx أو csv
              </Typography>
              <Tooltip title="الملفُّ يملأُ كمّيَةَ العدِّ، والشهادةُ تُقرَأُ من الدفترِ — لا توقيعَ معَ الملفِّ">
                <Box component="span">
                  <input type="file" accept=".xlsx,.xls,.csv,.tsv" disabled={draftBusy}
                    aria-label="ملفُّ ورقةِ العدِّ" onChange={readFile} />
                </Box>
              </Tooltip>
            </Box>
          )}
        </Box>

        {draft && (
          <Box mt={2}>
            {draft.lines.length === 0 && (
              <Alert severity="info">
                لا رفَّ لهُ حركةُ استيرادٍ في هذا النطاقِ: المسوّدةُ فارغةٌ، فلا ورقةَ تُعتمَدُ بلا شاهدٍ.
              </Alert>
            )}
            {draft.unverifiedLines > 0 && (
              <Alert severity="error" sx={{ mb: 1.5 }}>
                {draft.unverifiedLines} سطراً بلا مصدرٍ مُفسَّرٍ: لا تُعتمَدُ ورقةٌ وفيها سؤالٌ،
                والشاشةُ لا تُسقِطُ السطرَ لتُخفيَهُ.
              </Alert>
            )}
            {draft.fileRows > 0 && (
              <Alert severity={draft.fileApplied > 0 ? 'info' : 'warning'} sx={{ mb: 1.5 }}>
                ملفُّ العدِّ: {draft.fileRows} سطرًا قُرِئَ، {draft.fileApplied} لبِسَ رفًّا.
                الرقمُ من الورقةِ والشهادةُ من الدفترِ، وما لم يلبَسْ رفًّا مذكورٌ سطرًا سطرًا.
              </Alert>
            )}
            {draft.fileNotes.length > 0 && (
              <Box sx={{ mb: 1.5 }}>
                {draft.fileNotes.map((note, i) => (
                  <Typography key={`${i}-${note}`} variant="caption" display="block" color="text.secondary">
                    {note}
                  </Typography>
                ))}
              </Box>
            )}
            {draft.lines.length > 0 && (
              <Table size="small" sx={{ minWidth: 780 }}>
                <TableHead>
                  <TableRow>
                    <TableCell>المادة</TableCell>
                    <TableCell>المستودع</TableCell>
                    <TableCell align="right">حركاتُ الاستيرادِ</TableCell>
                    <TableCell align="right">الرفُّ</TableCell>
                    <TableCell align="right">ما عُدَّ على الورقةِ</TableCell>
                    <TableCell>الشهادةُ</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {draft.lines.map((l) => (
                    <TableRow key={`${l.productId}-${l.warehouseId}`}>
                      <TableCell sx={{ maxWidth: 220 }}>
                        <Typography variant="body2" fontWeight={600} noWrap title={l.name}>{l.name}</Typography>
                        <Typography variant="caption" color="text.secondary">{l.code || '—'}</Typography>
                      </TableCell>
                      <TableCell>{l.warehouseName || '—'}</TableCell>
                      <TableCell align="right">{num(l.countedQuantity)} ({l.movementCount})</TableCell>
                      <TableCell align="right">{num(l.shelfQuantity)}</TableCell>
                      <TableCell align="right">
                        <TextField size="small" type="number"
                          inputProps={{
                            min: 0, step: '0.001', 'aria-label': `ما عُدَّ على الورقةِ لـ${l.name}`,
                          }}
                          value={l.countedQuantity ?? ''}
                          onChange={(e) => editSheetLine(l, e.target.value)} sx={{ width: 130 }} />
                        {l.countedQuantity == null && (
                          <Chip size="small" variant="outlined" color="warning" label="لم تُعَدَّ"
                            title="سطرٌ بلا عددٍ: لا يدخلُ الورقةَ ولا يُمسُّ رفُّهُ" />
                        )}
                      </TableCell>
                      <TableCell>
                        {l.sourceVerified
                          ? <Chip size="small" color="success" variant="outlined" label="مصدرٌ مُفسَّرٌ" />
                          : (
                            <Typography variant="caption" color="error.main" title={l.rejectionReason || ''}>
                              {l.rejectionReason || 'بلا مصدرٍ مُفسَّرٍ'}
                            </Typography>
                          )}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            )}
            <Box display="flex" justifyContent="space-between" alignItems="center" mt={1.5} gap={2}>
              <Typography variant="caption" color="text.secondary">
                سطورٌ مُفسَّرةٌ {draft.verifiedLines} · بلا ثمنٍ مدوَّنٍ {draft.unpricedLines} ·
                لم تُعَدَّ {uncountedDraftLines(draft)} · وحداتٌ {num(draft.totalUnits)}
              </Typography>
              {canSettle && (
                <Tooltip title="الاعتمادُ يربطُ حركةَ الاستيرادِ بالورقةِ: لا يُمحِي رقمًا ولا يُبدِّلُ تاريخًا، والسطرُ بلا عددٍ لا يدخلُ الورقةَ">
                  <Box>
                    <Button variant="contained" onClick={approveSheet}
                      disabled={draftBusy || draft.lines.length === 0 || draft.unverifiedLines > 0}>
                      {draftBusy ? 'يُقرَأُ...' : 'اعتمادُ الورقةِ ونسبةُ حركاتِها'}
                    </Button>
                  </Box>
                </Tooltip>
              )}
            </Box>
          </Box>
        )}
      </Paper>

      <Paper sx={{ borderRadius: 3, overflowX: 'auto' }}>
        {loading && <LinearProgress />}
        <Table size="small" sx={{ minWidth: 1180 }}>
          <TableHead>
            <TableRow>
              <TableCell>المادة</TableCell>
              <TableCell>المستودع</TableCell>
              <TableCell align="right">السجل</TableCell>
              <TableCell align="right">الرف</TableCell>
              <TableCell align="right">البطاقة</TableCell>
              <TableCell align="right">الورقة</TableCell>
              <TableCell align="center">رف − سجل</TableCell>
              <TableCell align="center">ورقة − دفترُ مساءِها</TableCell>
              <TableCell>يقين الثمن</TableCell>
              <TableCell>الفروقة</TableCell>
              <TableCell width={110}>إجراء</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {loading ? (
              <TableRow><TableCell colSpan={11} align="center"><CircularProgress size={26} /></TableCell></TableRow>
            ) : rows.length === 0 ? (
              <TableRow>
                <TableCell colSpan={11} align="center">
                  {board.rows.length === 0 ? 'لا أرقامَ بهذه الساعةِ: لا حركةَ ولا رفَّ ولا ورقةَ.' : 'لا فروقةَ في المعروضِ'}
                </TableCell>
              </TableRow>
            ) : rows.map((r) => (
              <TableRow key={`${r.productId}-${r.warehouseId}`} hover>
                <TableCell sx={{ maxWidth: 240 }}>
                  <Typography variant="body2" fontWeight={600} noWrap title={r.name}>{r.name}</Typography>
                  <Typography variant="caption" color="text.secondary">
                    {r.code || '—'}{r.unit ? ` · ${r.unit}` : ''}
                  </Typography>
                </TableCell>
                <TableCell>{r.warehouseName || '—'}</TableCell>
                <TableCell align="right">{num(r.ledgerQuantity)}</TableCell>
                <TableCell align="right">{num(r.shelfQuantity)}</TableCell>
                <TableCell align="right">{num(r.cardQuantity)}</TableCell>
                <TableCell align="right">
                  {r.countedQuantity == null
                    ? <Typography variant="caption" color="text.secondary">لا ورقةَ</Typography>
                    : (
                      <Box>
                        <Typography variant="body2">{num(r.countedQuantity)}</Typography>
                        <Typography variant="caption" color="text.secondary" title="ما كانَ الدفترُ يقرَأُهُ مساءَ يومِ العدِّ">
                          {r.countDocumentNumber || ''} · دفترُها {num(r.ledgerAtSheetDate)}
                        </Typography>
                      </Box>
                    )}
                </TableCell>
                <TableCell align="center"><GapCell value={r.shelfLedgerGap} /></TableCell>
                <TableCell align="center"><GapCell value={r.sheetLedgerGap} /></TableCell>
                <TableCell>
                  <Chip size="small" variant="outlined"
                    color={CERTAINTY[r.costConfidence || '']?.color || 'default'}
                    label={CERTAINTY[r.costConfidence || '']?.label || 'ثمنٌ مجهولٌ'} />
                </TableCell>
                <TableCell sx={{ maxWidth: 220 }}>
                  <Typography variant="caption" noWrap title={r.cause}>{r.cause}</Typography>
                </TableCell>
                <TableCell>
                  <Tooltip title="مسارُ الرصيدِ: ما كانَ يومَ العدِّ وما تحرّكَ بعدَه">
                    <IconButton size="small" aria-label="مسارُ الرصيدِ" onClick={() => openTrail(r)}>
                      <TrailIcon fontSize="small" />
                    </IconButton>
                  </Tooltip>
                  {canSettle && r.actionable && (
                    <Tooltip title="إغلاقُ هذا السطرِ بحركةٍ موثَّقةٍ بسببِها">
                      <IconButton size="small" color="primary" aria-label="تسويةُ هذا السطرِ"
                        onClick={() => openSettle(r)}>
                        <SettleIcon fontSize="small" />
                      </IconButton>
                    </Tooltip>
                  )}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </Paper>

      <Box mt={1}>
        <Typography variant="caption" color="text.secondary">
          وحداتُ الرفوفِ {num(board.rows.reduce((a, r) => a + r.shelfQuantity, 0))} ·
          وحداتُ السجلِّ {num(board.rows.reduce((a, r) => a + r.ledgerQuantity, 0))} ·
          سطورٌ عليها ورقةٌ {board.countedRows} · وحداتٌ عليها فروقةٌ {num(board.gapUnits)}
        </Typography>
      </Box>

      <Dialog open={!!target} onClose={() => setTarget(null)} maxWidth="sm" fullWidth>
        <DialogTitle>
          {target ? `تسويةُ سطرٍ واحدٍ: ${target.name} في ${target.warehouseName || '—'}` : ''}
        </DialogTitle>
        <DialogContent>
          {target && (
            <>
              <Alert severity="info" sx={{ mb: 2 }}>
                الحركةُ تُكتَبُ بتاريخِ اليومِ ولا تُعيدُ رسمَ الماضي: السجلُّ والورقةُ يبقيانِ كما وقعا.
              </Alert>
              <Grid container spacing={1} sx={{ mb: 2 }}>
                <Grid item xs={3}><Typography variant="caption" display="block">السجلُّ</Typography><Typography>{num(target.ledgerQuantity)}</Typography></Grid>
                <Grid item xs={3}><Typography variant="caption" display="block">الرفُّ</Typography><Typography>{num(target.shelfQuantity)}</Typography></Grid>
                <Grid item xs={3}><Typography variant="caption" display="block">الورقةُ</Typography><Typography>{num(target.countedQuantity)}</Typography></Grid>
                <Grid item xs={3}>
                  <Typography variant="caption" display="block">دفترُ مساءِ الورقةِ</Typography>
                  <Typography>{num(target.ledgerAtSheetDate)}</Typography>
                </Grid>
              </Grid>
              <TextField fullWidth sx={{ mb: 2 }} type="number" label="ما قرأتَهُ على الورقةِ"
                value={counted} onChange={(e) => setCounted(e.target.value)} inputProps={{ min: 0, step: '0.001' }}
                helperText="الرقمُ المبدئيُّ ما تُنتِجُهُ الورقةُ زائدَ ما تحرَّكَ بعدَها: عدِّلَهُ إنْ قرأتَ على الرفِّ غيرَهُ." />
              <TextField fullWidth multiline minRows={2}
                label="السببُ: رقمُ ورقةِ الجردِ أو المستندُ" value={reason}
                onChange={(e) => setReason(e.target.value)}
                helperText="بلا سببٍ مسمّى لا تُغلَقُ فروقةٌ: الحركةُ تُقرَأُ في الدفترِ شاهدًا لا زينةً." />
            </>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setTarget(null)}>إلغاء</Button>
          <Button variant="contained" disabled={saving || !reason.trim() || counted.trim() === ''}
            onClick={submit}>
            {saving ? 'يُكتَبُ...' : 'اُكتُبِ الحركةَ'}
          </Button>
        </DialogActions>
      </Dialog>

      <Dialog open={!!trail} onClose={() => setTrail(null)} maxWidth="sm" fullWidth>
        <DialogTitle>
          {trail ? `مسارُ الرصيدِ: ${trail.row.name} في ${trail.row.warehouseName || '—'}` : ''}
        </DialogTitle>
        <DialogContent>
          {!trail?.data ? (
            <Box display="flex" justifyContent="center" p={3}><CircularProgress size={26} /></Box>
          ) : (
            <>
              <Alert severity="info" sx={{ mb: 2 }}>
                رصيدُ مساءِ {new Date(trail.data.openingDate).toLocaleDateString('ar-EG')}: {num(trail.data.openingQuantity)}
                {' — '}{trail.data.openingSource || 'لا مصدرَ مُسمّى'}
              </Alert>
              <Table size="small">
                <TableHead>
                  <TableRow>
                    <TableCell>اليومُ</TableCell>
                    <TableCell align="right">واردٌ</TableCell>
                    <TableCell align="right">صادرٌ</TableCell>
                    <TableCell align="right">الرصيدُ</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {trail.data.days.map((d) => (
                    <TableRow key={d.date}>
                      <TableCell>{new Date(d.date).toLocaleDateString('ar-EG')}</TableCell>
                      <TableCell align="right">{num(d.inQty)}</TableCell>
                      <TableCell align="right">{num(d.outQty)}</TableCell>
                      <TableCell align="right">{num(d.closing)}</TableCell>
                    </TableRow>
                  ))}
                  {trail.data.days.length === 0 && (
                    <TableRow><TableCell colSpan={4} align="center">لا حركةَ بعدَ يومِ العدِّ</TableCell></TableRow>
                  )}
                </TableBody>
              </Table>
              <Typography variant="body2" sx={{ mt: 1.5 }}>
                رصيدُ البطاقةِ عندَ القراءةِ: {num(trail.data.closingQuantity)}
              </Typography>
            </>
          )}
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setTrail(null)}>إغلاق</Button>
        </DialogActions>
      </Dialog>
    </Box>
  );
}
