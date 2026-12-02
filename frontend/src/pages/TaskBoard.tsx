import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  Box, Typography, Paper, Button, Grid, Alert, Chip, CircularProgress, Stack, Tooltip,
  ToggleButtonGroup, ToggleButton, MenuItem, Select, InputLabel, FormControl, Switch,
  FormControlLabel, Menu, IconButton, Snackbar, Autocomplete, TextField, Divider,
  Dialog, DialogTitle, DialogContent, DialogActions, Stepper, Step, StepLabel, StepContent,
} from '@mui/material';
import {
  Refresh as RefreshIcon, LocalShipping as InstallIcon, SupportAgent as TicketIcon,
  Warning as WarnIcon, Today as TodayIcon, Schedule as ClockIcon, Add as AddIcon,
  Phone as PhoneIcon, MoreVert as MoreIcon, AssignmentInd as AssignIcon, LinkOff as UnassignIcon, OpenInNew as OpenIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';

const money0 = (v: any) => Number(v || 0);
const age = (h?: number) => (h == null ? '—' : h < 1 ? 'الآن' : h < 24 ? `قبل ${Math.round(h)} س` : `قبل ${Math.round(h / 24)} يوم`);
const stamp = (v?: string) => (v ? new Date(v).toLocaleString('ar-EG', { dateStyle: 'short', timeStyle: 'short' }) : '—');
const day = (v?: string) => (v ? new Date(v).toLocaleDateString('ar-EG', { weekday: 'short', day: 'numeric', month: 'short' }) : '—');

// datetime-local يريد «2026-11-26T10:00» بالتوقيت المحلي لا UTC، وإلا قفز الموعد ساعةً
// كل مرة يفتحها الموظف.
const toLocalInput = (d: Date) => {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}T${p(d.getHours())}:${p(d.getMinutes())}`;
};

const PRIORITY: Record<string, any> = { Urgent: 'error', High: 'warning', Medium: 'info', Low: 'default' };
const STAGE_TONE: Record<string, string> = { new: 'primary.main', doing: 'warning.main', done: 'success.main', closed: 'text.disabled' };

type Card = {
  kind: 'ticket' | 'install'; id: number; stage: string; status: string; title: string;
  clientName?: string; phone?: string; priority?: string; branchName?: string;
  assignedName?: string; assignedTo?: number | null; ageHours?: number; scheduledDate?: string;
  overdue?: boolean; isToday?: boolean; unassigned?: boolean; replies?: number; address?: string;
  requestNumber?: string;
};

function TaskCard({ card, canMove, onMenu }: any) {
  return (
    <Paper variant="outlined" draggable={canMove}
      onDragStart={(e) => { e.dataTransfer.setData('text/plain', `${card.kind}:${card.id}`); e.dataTransfer.effectAllowed = 'move'; }}
      onClick={(e) => canMove && onMenu(e, card)}
      sx={{
        p: 1, borderRadius: 2, bgcolor: 'background.paper', cursor: canMove ? 'pointer' : 'default',
        borderRight: '4px solid', borderRightColor: card.kind === 'ticket' ? 'secondary.main' : 'info.main',
        '&:hover': canMove ? { borderColor: 'primary.light', boxShadow: 2 } : {},
      }}>
      <Stack direction="row" spacing={.5} alignItems="center" justifyContent="space-between" sx={{ mb: .5 }}>
        <Chip size="small" color={card.kind === 'ticket' ? 'secondary' : 'info'} variant="outlined"
          icon={card.kind === 'ticket' ? <TicketIcon /> : <InstallIcon />}
          label={card.kind === 'ticket' ? 'تذكرة' : 'تركيب'} />
        <Box sx={{ display: 'flex', gap: .5, alignItems: 'center' }}>
          {card.kind === 'ticket' && card.priority && (
            <Chip size="small" color={PRIORITY[card.priority] || 'default'} label={card.priority} />
          )}
          {card.replies ? <Chip size="small" variant="outlined" label={`${card.replies} ردّ`} /> : null}
          {canMove && <IconButton size="small" onClick={(e) => { e.stopPropagation(); onMenu(e, card); }}><MoreIcon fontSize="small" /></IconButton>}
        </Box>
      </Stack>

      <Typography variant="body2" fontWeight={700} sx={{ lineHeight: 1.35, mb: .5 }}>{card.title}</Typography>
      <Typography variant="caption" color="text.secondary" display="block" noWrap>
        {card.clientName || 'بلا عميل'}{card.branchName ? ` · ${card.branchName}` : ''}
      </Typography>
      {card.address && <Typography variant="caption" color="text.secondary" display="block" noWrap>{card.address}</Typography>}

      <Stack direction="row" spacing={.5} alignItems="center" sx={{ mt: .75, flexWrap: 'wrap', gap: .5 }}>
        <Chip size="small" variant="outlined" icon={<ClockIcon />} label={age(card.ageHours)} />
        {card.scheduledDate && (
          <Chip size="small" variant="outlined" icon={<TodayIcon />} label={day(card.scheduledDate)}
            color={card.overdue ? 'error' : card.isToday ? 'warning' : 'default'} />
        )}
        {card.overdue && <Chip size="small" color="error" icon={<WarnIcon />} label="متأخر" />}
        {card.phone && <Chip size="small" variant="outlined" icon={<PhoneIcon />} label={card.phone}
          onClick={(e: any) => { e.stopPropagation(); window.location.href = `tel:${card.phone}`; }} />}
      </Stack>

      <Box sx={{ mt: .75, display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
        <Typography variant="caption" color={card.unassigned ? 'warning.main' : 'text.secondary'} fontWeight={card.unassigned ? 700 : 400}>
          {card.assignedName || 'بلا مُسند'}
        </Typography>
        <Typography variant="caption" color="text.secondary">{card.status}</Typography>
      </Box>
    </Paper>
  );
}

const STAGE_LABELS: Record<string, string> = { new: 'جديد', doing: 'قيد العمل', done: 'أُنجز', closed: 'مغلق / ملغى' };
const STAGE_ORDER = ['new', 'doing', 'done', 'closed'];

function InstallWizard({ open, onClose, onDone, clients, staff }: any) {
  const [step, setStep] = useState(0);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [conflict, setConflict] = useState<any>(null);
  const [form, setForm] = useState({
    clientId: null as any, contactName: '', phone: '', address: '', description: '',
    assignedTo: '' as any, scheduledDate: '',
  });

  useEffect(() => {
    if (!open) {
      setStep(0); setError(''); setConflict(null); setBusy(false);
      setForm({ clientId: null, contactName: '', phone: '', address: '', description: '', assignedTo: '', scheduledDate: '' });
    }
  }, [open]);

  // العنوان يُسحب من ملف العميل: موظفٌ يكتب عنواناً حرّاً كل مرة لا يملك تقريراً بعده.
  useEffect(() => {
    const c = form.clientId;
    if (!c?.id) return;
    let alive = true;
    api.get(`/clients/${c.id}`)
      .then((res) => {
        if (!alive) return;
        const d = res.data?.data || {};
        setForm((f) => ({
          ...f,
          phone: f.phone || d.phone || '',
          contactName: f.contactName || d.fullName || '',
          address: f.address || [d.city, d.area, d.address].filter(Boolean).join(' — '),
        }));
      })
      .catch(() => { /* المنتقى بلا تفصيل: يبقى الموظف كاتباً العنوان */ });
    return () => { alive = false; };
  }, [form.clientId?.id]);

  useEffect(() => {
    if (!form.assignedTo || !form.scheduledDate) { setConflict(null); return; }
    let alive = true;
    api.get('/client-requests/installations/conflicts', {
      params: { techId: form.assignedTo, date: new Date(form.scheduledDate).toISOString() },
    }).then((res) => {
      if (!alive) return;
      setConflict(res.data?.data ?? null);
      noteRead('تعارض المواعيد');
    }).catch((err) => {
      // «لا تعارضَ» نتيجةُ سؤالٍ، لا غيابُ سؤالٍ: صفرُ التحذيرِ هنا يعني أنَّ فنيَّينِ
      // في بيتينِ في الساعةِ ذاتِها، والسببُ أنَّ الخدمةَ لم تُجِبْ لا أنَّ اليومَ فارغٌ.
      if (alive) { noteUnread('تعارض المواعيد', err); setConflict(null); }
    });
    return () => { alive = false; };
  }, [form.assignedTo, form.scheduledDate]);

  const stepReady = [
    !!form.clientId,
    form.phone.trim().length >= 6 && form.address.trim().length >= 5 && form.description.trim().length >= 10,
    true,
    true,
  ][step];

  const tech = staff.find((u: any) => String(u.id) === String(form.assignedTo));

  const submit = async () => {
    setBusy(true); setError('');
    try {
      const res = await api.post('/client-requests/installations', {
        clientId: form.clientId.id,
        contactName: form.contactName.trim() || form.clientId.fullName || null,
        phone: form.phone.trim(),
        address: form.address.trim(),
        description: form.description.trim(),
        assignedTo: form.assignedTo ? Number(form.assignedTo) : null,
        scheduledDate: form.scheduledDate ? new Date(form.scheduledDate).toISOString() : null,
      });
      onDone(res.data?.message || 'سُجّل طلب تركيب');
      onClose();
    } catch (e: any) {
      setError(e.response?.data?.message || 'تعذّر تسجيل طلب التركيب');
      setStep(0);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open={open} onClose={onClose} fullWidth maxWidth="sm">
      <DialogTitle>معالج تسجيل تركيب</DialogTitle>
      <DialogContent dividers>
        <Stepper activeStep={step} orientation="vertical">
          <Step>
            <StepLabel>العميل</StepLabel>
            <StepContent>
              <Autocomplete options={clients} getOptionLabel={(o: any) => o.fullName || o.username || `عميل ${o.id}`}
                value={form.clientId} onChange={(_: any, v: any) => setForm((f) => ({ ...f, clientId: v }))}
                isOptionEqualToValue={(o: any, v: any) => o.id === v?.id}
                renderInput={(p) => <TextField {...p} size="small" label="ابحث بالاسم أو الرقم" placeholder="مثال: أبو سامر" />} />
              <Typography variant="caption" color="text.secondary" display="block" sx={{ mt: 1 }}>
                الطلب يُسجَّل باسم عميلٍ موجود — لا زبونٌ حرّ بلا ملف.
              </Typography>
            </StepContent>
          </Step>

          <Step>
            <StepLabel>الموقع والوصف</StepLabel>
            <StepContent>
              <Stack spacing={1.25}>
                <TextField size="small" label="اسم جهة الاتصال" value={form.contactName}
                  onChange={(e) => setForm((f) => ({ ...f, contactName: e.target.value }))} />
                <TextField size="small" label="الهاتف" value={form.phone} inputProps={{ style: { direction: 'ltr' } }}
                  onChange={(e) => setForm((f) => ({ ...f, phone: e.target.value }))} />
                <TextField size="small" label="العنوان" value={form.address}
                  onChange={(e) => setForm((f) => ({ ...f, address: e.target.value }))} />
                <TextField size="small" multiline minRows={3} label="طبيعة العمل" value={form.description}
                  helperText="عشر خانات على الأقل: الطابق، مسار الكابل، مصدر التغذية"
                  onChange={(e) => setForm((f) => ({ ...f, description: e.target.value }))} />
              </Stack>
            </StepContent>
          </Step>

          <Step>
            <StepLabel>الفنّي والموعد</StepLabel>
            <StepContent>
              <Stack spacing={1.25}>
                <FormControl size="small" fullWidth>
                  <InputLabel>الفنّي المسؤول</InputLabel>
                  <Select label="الفنّي المسؤول" value={form.assignedTo}
                    onChange={(e) => setForm((f) => ({ ...f, assignedTo: e.target.value }))}>
                    <MenuItem value="">— بلا إسناد (يبقى في الطابور)</MenuItem>
                    {staff.map((u: any) => <MenuItem key={u.id} value={String(u.id)}>{u.fullName || u.username}</MenuItem>)}
                  </Select>
                </FormControl>
                <TextField size="small" type="datetime-local" label="موعد الزيارة"
                  InputLabelProps={{ shrink: true }} inputProps={{ style: { direction: 'ltr' } }}
                  value={form.scheduledDate}
                  onChange={(e) => setForm((f) => ({ ...f, scheduledDate: e.target.value }))} />
                {conflict && form.assignedTo && (
                  <Alert severity={conflict.busy ? 'warning' : conflict.sameDay ? 'info' : 'success'} sx={{ py: .5 }}>
                    <Typography variant="caption" display="block">
                      {conflict.sameDay === 0
                        ? 'لا موعدٍ مسجّل لهذا الفنّي في هذا اليوم'
                        : `${conflict.sameDay} موعداً في ${day(conflict.date)}${conflict.sameHour ? ` · ${conflict.sameHour} في الساعة نفسها` : ''}`}
                      {conflict.busy ? ' — يومٌ مثقل، تأكّد قبل الإسناد' : '.'}
                    </Typography>
                    {(conflict.slots || []).slice(0, 3).map((s: any) => (
                      <Typography key={s.id} variant="caption" color="text.secondary" display="block">
                        {stamp(s.scheduledDate)} — {s.clientName || s.requestNumber}
                      </Typography>
                    ))}
                  </Alert>
                )}
                <Typography variant="caption" color="text.secondary">
                  بلا موعدٍ محدد مع فنّي يثبّت الخادم موعداً الساعة العاشرة صباح اليوم.
                </Typography>
              </Stack>
            </StepContent>
          </Step>

          <Step>
            <StepLabel>مراجعة</StepLabel>
            <StepContent>
              <Stack spacing={.5}>
                <Typography variant="body2"><b>العميل:</b> {form.clientId?.fullName || form.clientId?.username}</Typography>
                <Typography variant="body2"><b>الهاتف:</b> <span style={{ direction: 'ltr' }}>{form.phone}</span></Typography>
                <Typography variant="body2"><b>العنوان:</b> {form.address}</Typography>
                <Typography variant="body2" color="text.secondary">{form.description}</Typography>
                <Typography variant="body2"><b>الفنّي:</b> {tech ? (tech.fullName || tech.username) : 'بلا إسناد'}</Typography>
                <Typography variant="body2"><b>الموعد:</b> {form.scheduledDate ? stamp(new Date(form.scheduledDate).toISOString()) : 'يُحدَّد لاحقاً'}</Typography>
              </Stack>
            </StepContent>
          </Step>
        </Stepper>
        {error && <Alert severity="error" sx={{ mt: 1 }} onClose={() => setError('')}>{error}</Alert>}
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose}>إلغاء</Button>
        {step > 0 && <Button onClick={() => setStep(step - 1)}>سابق</Button>}
        {step < 3
          ? <Button variant="contained" disabled={!stepReady} onClick={() => setStep(step + 1)}>التالي</Button>
          : <Button variant="contained" disabled={busy} startIcon={busy ? <CircularProgress size={16} /> : <AddIcon />} onClick={submit}>تسجيل الطلب</Button>}
      </DialogActions>
    </Dialog>
  );
}

export default function TaskBoard() {
  const nav = useNavigate();
  const { user, hasAnyPermission } = useAuth();
  const canManage = hasAnyPermission('requests.manage', 'tickets.manage');
  // التذاكر مقفولة بالدور على الخادم (Admin/Support)، فاللوحة تعرض ما يُقبل فعله فقط.
  const writesTickets = !!user?.isAdmin || user?.role === 'Admin' || user?.role === 'Support';

  const [board, setBoard] = useState<any>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [toast, setToast] = useState<{ text: string; bad?: boolean } | null>(null);
  const [anchor, setAnchor] = useState<null | HTMLElement>(null);
  const [anchorCard, setAnchorCard] = useState<Card | null>(null);
  const [dragOver, setDragOver] = useState('');

  const [kind, setKind] = useState('all');
  const [days, setDays] = useState(30);
  const [tech, setTech] = useState('');
  const [branch, setBranch] = useState('');
  const [mine, setMine] = useState(false);
  const [auto, setAuto] = useState(false);
  const [wizard, setWizard] = useState(false);
  const [clients, setClients] = useState<any[]>([]);
  const [staff, setStaff] = useState<any[]>([]);
  const timer = useRef<any>(null);
  const seq = useRef(0);

  const load = useCallback(async (quiet = false) => {
    if (!quiet) setLoading(true);
    if (!quiet) setError('');
    const n = ++seq.current;
    try {
      const params: any = { days };
      if (kind !== 'all') params.kind = kind;
      if (tech) params.tech = tech;
      if (branch) params.branch = branch;
      if (mine) params.mine = true;
      const res = await api.get('/tasks/board', { params });
      // فلترةٌ سريعةٌ متتابعةٌ قد تُرجع ردّها الأقدم لاحقاً، فتُطلى اللوحة بغير ما طُلب.
      if (n !== seq.current) return;
      setBoard(res.data?.data ?? null);
    } catch (e: any) {
      if (n !== seq.current) return;
      setError(e.response?.data?.message || 'تعذّر تحميل لوحة المهام');
    } finally {
      if (n === seq.current) setLoading(false);
    }
  }, [kind, days, tech, branch, mine]);

  useEffect(() => { load(); }, [load]);

  useEffect(() => {
    if (!auto) { if (timer.current) clearInterval(timer.current); return; }
    timer.current = setInterval(() => load(true), 45000);
    return () => clearInterval(timer.current);
  }, [auto, load]);

  // المنتقيات تُحمّل مرةً واحدة: قائمة العملاء كاملةٌ وقائمة الموظفين تُقرأ بلا صلاحياتهم.
  useEffect(() => {
    let alive = true;
    Promise.all([
      api.get('/clients/options')
        .then((r) => { noteRead('المشتركون'); return r; })
        .catch((err) => { noteUnread('المشتركون', err); return null; }),
      api.get('/users', { params: { pageSize: 200 } })
        .then((r) => { noteRead('الموظفون'); return r; })
        .catch((err) => { noteUnread('الموظفون', err); return null; }),
    ]).then(([c, u]) => {
      if (!alive) return;
      const cd = c?.data?.data ?? [];
      setClients(Array.isArray(cd) ? cd : []);
      const ud = u?.data?.data?.data ?? u?.data?.data ?? [];
      setStaff((Array.isArray(ud) ? ud : []).filter((x: any) => x.status !== 'Inactive' && x.role !== 'Client'));
    });
    return () => { alive = false; };
  }, []);

  const moveOne = useCallback(async (card: Card, stage: string, extra: any = {}) => {
    try {
      const res = await api.post('/tasks/board/move', {
        kind: card.kind, id: card.id, stage,
        assignTo: extra.assignTo ?? null,
        unassign: !!extra.unassign,
        scheduledDate: extra.scheduledDate ?? null,
        note: extra.note ?? null,
      });
      setToast({ text: res.data?.message || 'تم التحريك' });
      load(true);
    } catch (e: any) {
      const status = e.response?.status;
      setToast({
        bad: true,
        text: status === 403
          ? 'دورك لا يسمح بتحريك التذاكر — التركيبات مسموحة'
          : (e.response?.data?.message || 'تعذّر تحريك البطاقة'),
      });
    }
  }, [load]);

  const onDrop = (stageKey: string) => (e: React.DragEvent) => {
    e.preventDefault();
    setDragOver('');
    if (!canManage) { setToast({ bad: true, text: 'لا صلاحية تحريك لديك' }); return; }
    const [k, id] = String(e.dataTransfer.getData('text/plain')).split(':');
    const card = (board?.stages ?? []).flatMap((s: any) => s.cards).find((c: any) => c.kind === k && String(c.id) === id);
    if (!card || card.stage === stageKey) return;
    // تركيبٌ إلى «قيد العمل»: الموعد قرارٌ ميداني، فلا يُختم افتراضياً بصمت.
    if (card.kind === 'install' && stageKey === 'doing') {
      const d = new Date(); d.setDate(d.getDate() + 1); d.setHours(10, 0, 0, 0);
      moveOne(card, stageKey, { scheduledDate: new Date(toLocalInput(d)).toISOString() });
      return;
    }
    moveOne(card, stageKey);
  };

  const openMenu = (e: React.MouseEvent, card: Card) => {
    setAnchor(e.currentTarget as HTMLElement);
    setAnchorCard(card);
  };
  const runMove = (card: Card, stage: string, extra: any = {}) => {
    setAnchor(null); setAnchorCard(null);
    moveOne(card, stage, extra);
  };

  // قائمة «techs» في ردّ اللوحة لا تحمل إلا من أُسند إليه عملٌ فعلاً، فإسنادٌ منها
  // لن يقترح الفنّي الفارغ — وهو بالضبط من يجب أن يُسند إليه.
  const assignees = useMemo(() => {
    const load = (board?.techs ?? []) as any[];
    const byId = new Map(load.map((t: any) => [Number(t.id), t]));
    // شاشة من بلا users.view لا يفتح لها منتقي الموظفين — تُسند ممّن على اللوحة.
    const source = staff.length ? staff : load.map((t: any) => ({ id: t.id, fullName: t.name }));
    return source
      .map((u: any) => {
        const t = byId.get(Number(u.id));
        return {
          id: Number(u.id),
          name: u.fullName || u.username || u.name,
          active: t?.active ?? 0,
          overdue: t?.overdue ?? 0,
        };
      })
      .sort((a, b) => a.active - b.active || (a.name || '').localeCompare(b.name || '', 'ar'));
  }, [staff, board?.techs]);

  const stages = board?.stages ?? [];  const techs: any[] = board?.techs ?? [];
  const branches: any[] = board?.branches ?? [];
  const totals = useMemo(() => stages.reduce((a: number, s: any) => a + money0(s.count), 0), [stages]);

  return (
    <Box sx={{ p: 2 }}>
      <Stack direction="row" spacing={1.5} alignItems="center" justifyContent="space-between"
        sx={{ mb: 1.5, flexWrap: 'wrap', gap: 1 }}>
        <Box>
          <Typography variant="h4" sx={{ fontWeight: 700 }}>لوحة المهام</Typography>
          <Typography variant="body2" color="text.secondary">
            تذاكر الدعم وطلبات التركيب في طابورٍ واحد — {totals} مهمة{board?.trimmed ? ' · البطاقات مقصوصة عند 150' : ''}
            {board?.generatedAt ? ` · آخر تحديث ${stamp(board.generatedAt)}` : ''}
          </Typography>
        </Box>
        <Stack direction="row" spacing={1} alignItems="center">
          {canManage && hasAnyPermission('requests.manage') && (
            <Button variant="contained" size="small" startIcon={<AddIcon />} onClick={() => setWizard(true)}>معالج تركيب</Button>
          )}
          <Tooltip title="تحديث كل 45 ثانية">
            <FormControlLabel control={<Switch checked={auto} onChange={(e) => setAuto(e.target.checked)} size="small" />} label="حيّ" />
          </Tooltip>
          <Button variant="outlined" size="small" startIcon={<RefreshIcon />} onClick={() => load()}>تحديث</Button>
        </Stack>
      </Stack>

      <Paper variant="outlined" sx={{ p: 1, mb: 1.5, borderRadius: 2 }}>
        <Stack direction="row" spacing={1} alignItems="center" sx={{ flexWrap: 'wrap', gap: 1 }}>
          <ToggleButtonGroup size="small" exclusive value={kind} onChange={(_: any, v: any) => v && setKind(v)}>
            <ToggleButton value="all">الكل</ToggleButton>
            <ToggleButton value="ticket"><Stack direction="row" spacing={.5} alignItems="center"><TicketIcon fontSize="small" /><Typography variant="body2">تذاكر</Typography></Stack></ToggleButton>
            <ToggleButton value="install"><Stack direction="row" spacing={.5} alignItems="center"><InstallIcon fontSize="small" /><Typography variant="body2">تركيبات</Typography></Stack></ToggleButton>
          </ToggleButtonGroup>

          <ToggleButtonGroup size="small" exclusive value={days} onChange={(_: any, v: any) => v && setDays(v)}>
            {[7, 30, 90, 365].map((d) => <ToggleButton key={d} value={d}>{`${d} يوم`}</ToggleButton>)}
          </ToggleButtonGroup>

          <FormControl size="small" sx={{ minWidth: 150 }}>
            <InputLabel>الفرع</InputLabel>
            <Select label="الفرع" value={branch} displayEmpty onChange={(e) => setBranch(e.target.value)}>
              <MenuItem value="">كل الفروع</MenuItem>
              {branches.map((b) => <MenuItem key={b.id} value={String(b.id)}>{b.name}</MenuItem>)}
            </Select>
          </FormControl>

          <FormControl size="small" sx={{ minWidth: 170 }}>
            <InputLabel>الفنّي</InputLabel>
            <Select label="الفنّي" value={tech} displayEmpty onChange={(e) => setTech(e.target.value)}>
              <MenuItem value="">كل الفنيين</MenuItem>
              {techs.map((t) => <MenuItem key={t.id} value={String(t.id)}>{`${t.name} — ${t.active} حيّة`}</MenuItem>)}
            </Select>
          </FormControl>

          <FormControlLabel control={<Switch checked={mine} onChange={(e) => setMine(e.target.checked)} size="small" />} label="ما إسندي" />
        </Stack>

        {techs.length > 0 && (
          <Stack direction="row" spacing={.5} sx={{ mt: 1, flexWrap: 'wrap', gap: .5 }}>
            {techs.map((t) => (
              <Tooltip key={t.id} title={`مفتوح ${t.active} · اليوم ${t.dueToday} · متأخر ${t.overdue}`}>
                <Chip size="small" variant={String(tech) === String(t.id) ? 'filled' : 'outlined'}
                  color={t.overdue ? 'error' : t.dueToday ? 'warning' : 'default'}
                  icon={<AssignIcon />} label={`${t.name} · ${t.active}`} onClick={() => setTech(String(tech) === String(t.id) ? '' : String(t.id))} />
              </Tooltip>
            ))}
          </Stack>
        )}
      </Paper>

      {error && <Alert severity="error" sx={{ mb: 1.5 }} onClose={() => setError('')}>{error}</Alert>}
      {loading && !board && <Box sx={{ display: 'flex', justifyContent: 'center', py: 6 }}><CircularProgress /></Box>}

      <Grid container spacing={1.5}>
        {stages.map((s: any) => (
          <Grid item xs={12} sm={6} lg={3} key={s.key}>
            <Paper variant="outlined" onDragOver={(e) => { e.preventDefault(); setDragOver(s.key); }}
              onDragLeave={() => setDragOver('')} onDrop={onDrop(s.key)}
              sx={{
                p: 1, borderRadius: 2, minHeight: 220, height: '100%',
                bgcolor: dragOver === s.key ? 'action.hover' : 'background.default',
                borderTop: '3px solid', borderTopColor: STAGE_TONE[s.key],
                transition: 'background-color .15s',
              }}>
              <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between" sx={{ mb: 1 }}>
                <Typography variant="subtitle2" fontWeight={800}>{s.label}</Typography>
                <Stack direction="row" spacing={.5} alignItems="center">
                  {s.overdue > 0 && <Chip size="small" color="error" label={`${s.overdue} متأخر`} />}
                  {s.unassigned > 0 && <Chip size="small" color="warning" variant="outlined" label={`${s.unassigned} بلا مُسند`} />}
                  <Chip size="small" label={s.count} />
                </Stack>
              </Stack>

              {s.cards?.length === 0 && <Typography variant="caption" color="text.secondary">لا بطاقة هنا.</Typography>}
              {s.cards?.length > 0 && s.count > s.cards.length && (
                <Typography variant="caption" color="text.secondary" display="block" sx={{ mb: .75 }}>
                  يُعرض {s.cards.length} من {s.count} — وسّع المهلة أو قلّص الفلترة.
                </Typography>
              )}

              <Stack spacing={.75}>
                {(s.cards ?? []).map((c: Card) => (
                  <TaskCard key={`${c.kind}-${c.id}`} card={c} onMenu={openMenu}
                    canMove={canManage && (c.kind === 'install' || writesTickets)} />
                ))}
              </Stack>
            </Paper>
          </Grid>
        ))}
      </Grid>

      <Menu anchorEl={anchor} open={!!anchorCard} onClose={() => { setAnchor(null); setAnchorCard(null); }}
        slotProps={{ paper: { sx: { minWidth: 225, maxHeight: 420 } } }}>
        {anchorCard && STAGE_ORDER.filter((s) => s !== anchorCard.stage).map((s) => (
          <MenuItem key={s} onClick={() => runMove(anchorCard, s)}>
            <Stack direction="row" spacing={1} alignItems="center">
              <Box sx={{ width: 8, height: 8, borderRadius: '50%', bgcolor: STAGE_TONE[s] }} />
              <Typography variant="body2">{` إلى ${STAGE_LABELS[s]}`}</Typography>
            </Stack>
          </MenuItem>
        ))}
        {anchorCard && (
          <>
            <Divider />
            <Typography variant="caption" color="text.secondary" sx={{ px: 2, pt: .5 }}>إسناد إلى</Typography>
            {assignees.slice(0, 14).map((t) => (
              <MenuItem key={t.id} disabled={t.id === anchorCard.assignedTo}
                onClick={() => runMove(anchorCard, anchorCard.stage, { assignTo: t.id })}>
                <Stack direction="row" spacing={1} alignItems="center" justifyContent="space-between" sx={{ width: '100%' }}>
                  <Typography variant="body2" noWrap>{t.name}</Typography>
                  <Typography variant="caption" color={t.overdue ? 'error' : t.active ? 'text.secondary' : 'success.main'}>
                    {t.active ? `${t.active} حيّة` : 'فارغ'}
                  </Typography>
                </Stack>
              </MenuItem>
            ))}
            {assignees.length === 0 && <MenuItem disabled><Typography variant="body2">لا موظّين مطابقين</Typography></MenuItem>}
            <MenuItem disabled={!anchorCard.assignedTo} onClick={() => runMove(anchorCard, anchorCard.stage, { unassign: true })}>
              <Stack direction="row" spacing={1} alignItems="center">
                <UnassignIcon fontSize="small" /><Typography variant="body2">فكّ الإسناد</Typography>
              </Stack>
            </MenuItem>
            <Divider />
            <MenuItem onClick={() => { setAnchor(null); setAnchorCard(null); nav(anchorCard.kind === 'ticket' ? '/tickets' : '/client-requests'); }}>
              <Stack direction="row" spacing={1} alignItems="center">
                <OpenIcon fontSize="small" /><Typography variant="body2">فتح في شاشتها</Typography>
              </Stack>
            </MenuItem>
          </>
        )}
      </Menu>

      <InstallWizard open={wizard} onClose={() => setWizard(false)} clients={clients} staff={staff}
        onDone={(m: string) => { setToast({ text: m }); load(true); }} />

      <Snackbar open={!!toast} autoHideDuration={4200} onClose={() => setToast(null)} anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}
        message={toast?.text || ''}
        sx={{ '& .MuiSnackbarContent-root': { bgcolor: toast?.bad ? 'error.main' : 'success.main', fontWeight: 700 } }} />
    </Box>
  );
}
