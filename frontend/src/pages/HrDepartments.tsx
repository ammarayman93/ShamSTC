import { useCallback, useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
    Alert, Box, Button, Chip, CircularProgress, Dialog, DialogActions, DialogContent, DialogTitle,
    Divider, FormControlLabel, Grid, IconButton, MenuItem, Paper, Switch, Table, TableBody,
    TableCell, TableHead, TableRow, TextField, Tooltip, Typography,
} from '@mui/material';
import {
    Add as AddIcon, Business as BusinessIcon, Delete as DeleteIcon, Edit as EditIcon,
    FolderOpen as FolderIcon, Refresh as RefreshIcon, Search as SearchIcon, Visibility as ViewIcon,
} from '@mui/icons-material';
import api from '../services/api';
import { noteRead, noteUnread } from '../services/readState';
import { useAuth } from '../context/AuthContext';
import { apiError, fmtDay } from '../services/hrMeta';

interface Dept {
    id: number;
    code?: string | null;
    name: string;
    parentId?: number | null;
    parentName?: string | null;
    branchId?: number | null;
    branchName?: string | null;
    managerName?: string | null;
    description?: string | null;
    isActive: boolean;
    createdAt?: string;
    updatedAt?: string;
    employeeCount: number;
    childCount: number;
}

interface DeptDetail extends Dept {
    employees: { id: number; fullName: string; jobTitle?: string | null; status: string; managerName?: string | null }[];
    children: { id: number; code?: string | null; name: string; isActive: boolean }[];
}

interface BranchOption { id: number; name: string }

const emptyForm = {
    name: '', code: '', parentId: '' as '' | number, branchId: '' as '' | number,
    managerName: '', description: '', isActive: true,
};

export default function HrDepartments() {
    const { hasPermission } = useAuth();
    const navigate = useNavigate();
    const canManage = hasPermission('hr.departments.manage');

    const [rows, setRows] = useState<Dept[]>([]);
    const [branches, setBranches] = useState<BranchOption[]>([]);
    const [search, setSearch] = useState('');
    const [showInactive, setShowInactive] = useState(true);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [success, setSuccess] = useState('');
    const [formOpen, setFormOpen] = useState(false);
    const [editing, setEditing] = useState<Dept | null>(null);
    const [form, setForm] = useState(emptyForm);
    const [saving, setSaving] = useState(false);
    const [detail, setDetail] = useState<DeptDetail | null>(null);
    const [confirmDelete, setConfirmDelete] = useState<Dept | null>(null);

    const load = useCallback(async () => {
        setLoading(true);
        try {
            const res = await api.get('/hr/departments');
            const data = res.data?.data ?? res.data ?? [];
            setRows(Array.isArray(data) ? data : []);
            setError('');
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل الهيكل التنظيمي'));
        } finally {
            setLoading(false);
        }
    }, []);

    const loadBranches = useCallback(async () => {
        try {
            const res = await api.get('/branches');
            const data = res.data?.data ?? res.data ?? [];
            setBranches(Array.isArray(data) ? data.map((b: any) => ({ id: b.id, name: b.name })) : []);
            noteRead('الفروع');
        } catch (err) {
            noteUnread('الفروع', err);
            setBranches([]);
        }
    }, []);

    useEffect(() => {
        load();
        loadBranches();
    }, [load, loadBranches]);

    // الشجرة مسطّحة من السيرفر ( أب then اسم )، والعرض يحتاجها مرتّبة بالأبوة مع عمق.
    // زياراتٌ محميّة بمجموعة: حلقة محفوظة من قاعدة قديمة لا يجب أن تُجمّد المتصفّح.
    const tree = useMemo(() => {
        const visible = rows.filter((r) => showInactive || r.isActive);
        const ids = new Set(visible.map((r) => r.id));
        const byParent = new Map<number, Dept[]>();
        const roots: Dept[] = [];
        for (const r of visible) {
            const p = r.parentId && ids.has(r.parentId) ? r.parentId : null;
            if (p === null) roots.push(r);
            else {
                const list = byParent.get(p) ?? [];
                list.push(r);
                byParent.set(p, list);
            }
        }
        const out: { dept: Dept; depth: number }[] = [];
        const seen = new Set<number>();
        const walk = (list: Dept[], depth: number) => {
            for (const d of list.sort((a, b) => a.name.localeCompare(b.name, 'ar'))) {
                if (seen.has(d.id)) continue;
                seen.add(d.id);
                out.push({ dept: d, depth });
                walk(byParent.get(d.id) ?? [], depth + 1);
            }
        };
        walk(roots, 0);
        // قسمٌ أبوه محذوف أو معطّل ظهر ولم يُدرَج فوق: لا يُختفى من الشاشة، يُضاف في النهاية.
        for (const r of visible) if (!seen.has(r.id)) out.push({ dept: r, depth: 0 });
        return out;
    }, [rows, showInactive]);

    const ancestorsOf = (id: number): Set<number> => {
        const byId = new Map(rows.map((r) => [r.id, r]));
        const out = new Set<number>();
        let cur = byId.get(id);
        while (cur) {
            out.add(cur.id);
            cur = cur.parentId ? byId.get(cur.parentId) : undefined;
        }
        return out;
    };

    const descendantsOf = (id: number): Set<number> => {
        const children = new Map<number, number[]>();
        for (const r of rows) {
            if (!r.parentId) continue;
            const list = children.get(r.parentId) ?? [];
            list.push(r.id);
            children.set(r.parentId, list);
        }
        const out = new Set<number>();
        const stack = [id];
        while (stack.length) {
            const cur = stack.pop()!;
            for (const c of children.get(cur) ?? []) {
                if (out.has(c)) continue;
                out.add(c);
                stack.push(c);
            }
        }
        return out;
    };

    const openCreate = (parentId?: number) => {
        setEditing(null);
        setForm({ ...emptyForm, parentId: parentId ?? '' });
        setFormOpen(true);
    };

    const openEdit = (d: Dept) => {
        setEditing(d);
        setForm({
            name: d.name || '', code: d.code || '', parentId: d.parentId ?? '',
            branchId: d.branchId ?? '', managerName: d.managerName || '',
            description: d.description || '', isActive: d.isActive,
        });
        setFormOpen(true);
    };

    const submit = async () => {
        setSaving(true);
        const payload = {
            name: form.name.trim(),
            code: form.code.trim() || null,
            parentId: form.parentId === '' ? null : Number(form.parentId),
            branchId: form.branchId === '' ? null : Number(form.branchId),
            managerName: form.managerName.trim() || null,
            description: form.description.trim() || null,
            isActive: form.isActive,
        };
        try {
            const res = editing
                ? await api.put(`/hr/departments/${editing.id}`, payload)
                : await api.post('/hr/departments', payload);
            setSuccess(res.data?.message || 'تم حفظ القسم');
            setFormOpen(false);
            load();
        } catch (e: any) {
            setError(apiError(e, 'فشل حفظ القسم'));
        } finally {
            setSaving(false);
        }
    };

    const openDetail = async (id: number) => {
        try {
            const res = await api.get(`/hr/departments/${id}`);
            setDetail(res.data?.data ?? null);
        } catch (e: any) {
            setError(apiError(e, 'فشل تحميل القسم'));
        }
    };

    const remove = async (d: Dept) => {
        try {
            const res = await api.delete(`/hr/departments/${d.id}`);
            setSuccess(res.data?.message || 'تم حذف القسم');
            setConfirmDelete(null);
            load();
        } catch (e: any) {
            setError(apiError(e, 'تعذّر حذف القسم'));
            setConfirmDelete(null);
        }
    };

    // المرشّح للقسم الأعلى: لا نفسه، ولا آباؤه، ولا أحفاده — الثلاثة كلها تُنتج حلقة،
    // والسيرفر يرفض الاثنين الأخيرين؛ الأفضل ألا تُعرض أصلاً.
    const parentChoices = useMemo(() => {
        const banned = editing
            ? new Set([...ancestorsOf(editing.id), ...descendantsOf(editing.id)])
            : new Set<number>();
        return rows.filter((r) => r.isActive && !banned.has(r.id));
    }, [rows, editing]);   // eslint-disable-line react-hooks/exhaustive-deps

    const filtered = useMemo(() => {
        const s = search.trim().toLowerCase();
        if (!s) return tree;
        return tree.filter(({ dept }) =>
            [dept.name, dept.code, dept.parentName, dept.managerName, dept.branchName]
                .some((v) => (v || '').toLowerCase().includes(s)));
    }, [tree, search]);

    const roots = rows.filter((r) => !r.parentId);
    const emptyDepts = rows.filter((r) => r.isActive && r.employeeCount === 0 && r.childCount === 0);

    return (
        <Box>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={2} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>الهيكل التنظيمي</Typography>
                    <Typography variant="body2" color="text.secondary">
                        الأقسام وظيفةٌ لا مكان: الفرع جغرافيا، والقسم فريقٌ يعمل داخله أو خارجه.
                    </Typography>
                </Box>
                <Box display="flex" gap={1}>
                    <Button variant="outlined" startIcon={<RefreshIcon />} onClick={load}>تحديث</Button>
                    {canManage && <Button variant="contained" startIcon={<AddIcon />} onClick={() => openCreate()}>قسم جديد</Button>}
                </Box>
            </Box>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {success && <Alert severity="success" sx={{ mb: 2 }} onClose={() => setSuccess('')}>{success}</Alert>}

            <Grid container spacing={2} sx={{ mb: 2 }}>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800}>{rows.length}</Typography>
                        <Typography variant="body2" color="text.secondary">الأقسام</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800}>{rows.filter((r) => r.isActive).length}</Typography>
                        <Typography variant="body2" color="text.secondary">أقسام نشطة</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800}>{roots.length}</Typography>
                        <Typography variant="body2" color="text.secondary">أقسام جذر</Typography>
                    </Paper>
                </Grid>
                <Grid item xs={6} md={3}>
                    <Paper sx={{ p: 2, borderRadius: 3, textAlign: 'center' }}>
                        <Typography variant="h4" fontWeight={800} color={emptyDepts.length ? 'warning.main' : 'success.main'}>
                            {emptyDepts.length}
                        </Typography>
                        <Typography variant="body2" color="text.secondary">نشطة بلا موظفين</Typography>
                    </Paper>
                </Grid>
            </Grid>

            <Paper sx={{ p: 2, borderRadius: 3 }}>
                <Box display="flex" gap={1} alignItems="center" flexWrap="wrap" mb={1}>
                    <TextField size="small" label="بحث بالاسم أو الرمز أو المدير" value={search}
                        onChange={(e) => setSearch(e.target.value)} sx={{ minWidth: 280 }}
                        InputProps={{ startAdornment: <SearchIcon fontSize="small" /> }} />
                    <FormControlLabel sx={{ mr: 1 }}
                        control={<Switch size="small" checked={showInactive} onChange={(e) => setShowInactive(e.target.checked)} />}
                        label="إظهار المعطّلة"
                    />
                    <Box sx={{ flex: 1 }} />
                    <Typography variant="caption" color="text.secondary">
                        {filtered.length} من {tree.length} قسمًا معروضًا
                    </Typography>
                </Box>

                {loading ? (
                    <Box textAlign="center" p={4}><CircularProgress /></Box>
                ) : filtered.length === 0 ? (
                    <Typography color="text.secondary" textAlign="center" py={4}>
                        {rows.length === 0
                            ? (canManage
                                ? 'لا أقسام بعد — ابدأ بـ«قسم جديد» (إدارة، تقنية، مبيعات…) ثم عيّن الموظفين إليه.'
                                : 'لا أقسام مسجّلة — راجع مسؤول الهيكل.')
                            : 'لا قسم مطابق للبحث'}
                    </Typography>
                ) : (
                    <Table size="small">
                        <TableHead>
                            <TableRow>
                                <TableCell>القسم</TableCell>
                                <TableCell>الرمز</TableCell>
                                <TableCell>القسم الأعلى</TableCell>
                                <TableCell>الفرع</TableCell>
                                <TableCell>المدير</TableCell>
                                <TableCell align="center">الموظفون</TableCell>
                                <TableCell align="center">الحالة</TableCell>
                                <TableCell align="right">إجراءات</TableCell>
                            </TableRow>
                        </TableHead>
                        <TableBody>
                            {filtered.map(({ dept, depth }) => (
                                <TableRow key={dept.id} hover sx={{ opacity: dept.isActive ? 1 : 0.62 }}>
                                    <TableCell>
                                        <Box display="flex" alignItems="center" gap={0.75}>
                                            {depth > 0 && (
                                                <Typography variant="body2" color="text.secondary" sx={{ direction: 'ltr' }}>
                                                    {('  ').repeat(depth)}↳
                                                </Typography>
                                            )}
                                            <FolderIcon fontSize="small" color={depth ? 'disabled' : 'action'} />
                                            <Typography variant="body2" fontWeight={700}>{dept.name}</Typography>
                                            {depth === 0 && !dept.parentId && dept.childCount > 0 && (
                                                <Chip size="small" variant="outlined" label={`+${dept.childCount} فرعي`} />
                                            )}
                                        </Box>
                                        {dept.description && (
                                            <Typography variant="caption" color="text.secondary" display="block" noWrap>
                                                {dept.description}
                                            </Typography>
                                        )}
                                    </TableCell>
                                    <TableCell>{dept.code || '—'}</TableCell>
                                    <TableCell>{dept.parentName || '—'}</TableCell>
                                    <TableCell>{dept.branchName || '—'}</TableCell>
                                    <TableCell>{dept.managerName || '—'}</TableCell>
                                    <TableCell align="center">
                                        <Chip size="small"
                                            label={String(dept.employeeCount)}
                                            color={dept.employeeCount > 0 ? 'primary' : 'default'}
                                            onClick={() => openDetail(dept.id)} />
                                    </TableCell>
                                    <TableCell align="center">
                                        <Chip size="small" label={dept.isActive ? 'نشط' : 'معطّل'}
                                            color={dept.isActive ? 'success' : 'default'} />
                                    </TableCell>
                                    <TableCell align="right">
                                        <Tooltip title="موظفو القسم وأقسامه الفرعية">
                                            <IconButton size="small" onClick={() => openDetail(dept.id)}><ViewIcon /></IconButton>
                                        </Tooltip>
                                        {canManage && (
                                            <>
                                                <Tooltip title="قسم فرعي تحت هذا القسم">
                                                    <IconButton size="small" onClick={() => openCreate(dept.id)}><AddIcon /></IconButton>
                                                </Tooltip>
                                                <IconButton size="small" onClick={() => openEdit(dept)} title="تحرير"><EditIcon /></IconButton>
                                                <IconButton size="small" color="error" onClick={() => setConfirmDelete(dept)} title="حذف">
                                                    <DeleteIcon />
                                                </IconButton>
                                            </>
                                        )}
                                    </TableCell>
                                </TableRow>
                            ))}
                        </TableBody>
                    </Table>
                )}
            </Paper>

            {/* ===== قسم جديد / تحرير ===== */}
            <Dialog open={formOpen} onClose={() => setFormOpen(false)} maxWidth="sm" fullWidth>
                <DialogTitle>{editing ? `تحرير القسم: ${editing.name}` : 'قسم جديد'}</DialogTitle>
                <DialogContent dividers>
                    <Grid container spacing={2} sx={{ mt: 0 }}>
                        <Grid item xs={12} sm={8}>
                            <TextField fullWidth required size="small" label="اسم القسم" value={form.name}
                                onChange={(e) => setForm({ ...form, name: e.target.value })}
                                placeholder="التقنية، المبيعات، الدعم…" />
                        </Grid>
                        <Grid item xs={12} sm={4}>
                            <TextField fullWidth size="small" label="الرمز" value={form.code}
                                helperText="اختياري وفريد"
                                onChange={(e) => setForm({ ...form, code: e.target.value })} />
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" select label="القسم الأعلى" value={form.parentId}
                                onChange={(e) => setForm({ ...form, parentId: e.target.value === '' ? '' : Number(e.target.value) })}
                                helperText="لا يظهر هو ولا آباؤه ولا أحفاده: قسمٌ لا يكون أباً لنفسه">
                                <MenuItem value="">— جذر (بدون أعلى) —</MenuItem>
                                {parentChoices.map((p) => (
                                    <MenuItem key={p.id} value={p.id}>{p.name}{p.code ? ` (${p.code})` : ''}</MenuItem>
                                ))}
                            </TextField>
                        </Grid>
                        <Grid item xs={12} sm={6}>
                            <TextField fullWidth size="small" select label="الفرع" value={form.branchId}
                                onChange={(e) => setForm({ ...form, branchId: e.target.value === '' ? '' : Number(e.target.value) })}>
                                <MenuItem value="">— بلا فرع —</MenuItem>
                                {branches.map((b) => <MenuItem key={b.id} value={b.id}>{b.name}</MenuItem>)}
                            </TextField>
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth size="small" label="مدير القسم" value={form.managerName}
                                onChange={(e) => setForm({ ...form, managerName: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <TextField fullWidth size="small" multiline minRows={2} label="وصف/مهام" value={form.description}
                                onChange={(e) => setForm({ ...form, description: e.target.value })} />
                        </Grid>
                        <Grid item xs={12}>
                            <FormControlLabel
                                control={<Switch checked={form.isActive}
                                    onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />}
                                label="قسم نشط (يظهر في منتقى الموظف)"
                            />
                        </Grid>
                        {editing && (
                            <Grid item xs={12}>
                                <Alert severity="info">
                                    إنشاء {fmtDay(editing.createdAt)}
                                    {editing.updatedAt ? ` · آخر تعديل ${fmtDay(editing.updatedAt)}` : ''}
                                    {' · '}العطّل بدل الحذف إن أردت إبقاء التاريخ والأرشيف.
                                </Alert>
                            </Grid>
                        )}
                    </Grid>
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setFormOpen(false)}>إلغاء</Button>
                    <Button variant="contained" onClick={submit} disabled={saving || !form.name.trim()}>
                        {saving ? 'جارٍ الحفظ…' : 'حفظ'}
                    </Button>
                </DialogActions>
            </Dialog>

            {/* ===== تفاصيل القسم ===== */}
            <Dialog open={!!detail} onClose={() => setDetail(null)} maxWidth="md" fullWidth>
                <DialogTitle>
                    {detail?.name}
                    {detail?.code && <Chip size="small" sx={{ mr: 1 }} label={detail.code} />}
                    {detail && !detail.isActive && <Chip size="small" sx={{ mr: 1 }} color="default" label="معطّل" />}
                </DialogTitle>
                <DialogContent dividers>
                    {detail && (
                        <>
                            <Grid container spacing={1.5}>
                                <Grid item xs={6} sm={3}><Meta label="القسم الأعلى" value={detail.parentName || '—'} /></Grid>
                                <Grid item xs={6} sm={3}><Meta label="الفرع" value={detail.branchName || '—'} /></Grid>
                                <Grid item xs={6} sm={3}><Meta label="مدير القسم" value={detail.managerName || '—'} /></Grid>
                                <Grid item xs={6} sm={3}><Meta label="أقسام فرعية" value={String(detail.children?.length ?? 0)} /></Grid>
                            </Grid>
                            {detail.description && (
                                <Typography variant="body2" sx={{ mt: 1 }}>{detail.description}</Typography>
                            )}

                            {(detail.children?.length ?? 0) > 0 && (
                                <>
                                    <Divider sx={{ my: 2 }} />
                                    <Typography variant="subtitle2" fontWeight={700} gutterBottom>
                                        الأقسام الفرعية ({detail.children.length})
                                    </Typography>
                                    <Box display="flex" flexWrap="wrap" gap={1}>
                                        {detail.children.map((c) => (
                                            <Chip key={c.id} size="small" variant={c.isActive ? 'filled' : 'outlined'}
                                                label={c.code ? `${c.name} (${c.code})` : c.name}
                                                onClick={() => openDetail(c.id)} />
                                        ))}
                                    </Box>
                                </>
                            )}

                            <Divider sx={{ my: 2 }} />
                            <Box display="flex" justifyContent="space-between" alignItems="center">
                                <Typography variant="subtitle2" fontWeight={700}>
                                    موظفو القسم ({detail.employees?.length ?? 0})
                                </Typography>
                                <Button size="small" variant="outlined" startIcon={<BusinessIcon />}
                                    onClick={() => navigate('/hr/employees')}>صفحة الموظفين</Button>
                            </Box>
                            {(detail.employees?.length ?? 0) === 0 ? (
                                <Typography variant="body2" color="text.secondary" sx={{ mt: 1 }}>
                                    لا موظفين في هذا القسم — عيّنهم من صفحة الموظفين بحقل «القسم (الهيكل التنظيمي)».
                                </Typography>
                            ) : (
                                <Table size="small" sx={{ mt: 1 }}>
                                    <TableHead>
                                        <TableRow>
                                            <TableCell>الموظف</TableCell>
                                            <TableCell>المسمى</TableCell>
                                            <TableCell>مديره المباشر</TableCell>
                                            <TableCell align="center">الحالة</TableCell>
                                        </TableRow>
                                    </TableHead>
                                    <TableBody>
                                        {detail.employees.map((e) => (
                                            <TableRow key={e.id}>
                                                <TableCell>{e.fullName}</TableCell>
                                                <TableCell>{e.jobTitle || '—'}</TableCell>
                                                <TableCell>{e.managerName || '—'}</TableCell>
                                                <TableCell align="center">
                                                    <Chip size="small" label={e.status === 'Active' ? 'على رأس العمل' : e.status}
                                                        color={e.status === 'Active' ? 'success' : 'default'} />
                                                </TableCell>
                                            </TableRow>
                                        ))}
                                    </TableBody>
                                </Table>
                            )}
                        </>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setDetail(null)}>إغلاق</Button>
                    {canManage && detail && (
                        <Button variant="outlined" onClick={() => { const d = detail; setDetail(null); openEdit({ ...d, employeeCount: d.employees?.length ?? 0, childCount: d.children?.length ?? 0 } as Dept); }}>
                            تحرير
                        </Button>
                    )}
                </DialogActions>
            </Dialog>

            {/* ===== تأكيد الحذف ===== */}
            <Dialog open={!!confirmDelete} onClose={() => setConfirmDelete(null)} maxWidth="xs" fullWidth>
                <DialogTitle>حذف القسم</DialogTitle>
                <DialogContent dividers>
                    <Typography variant="body2">
                        سيُحذف «{confirmDelete?.name}» نهائيًا. السيرفر يرفض الحذف وهو يحمل موظفين
                        أو أقسامًا فرعية — انقلهم إلى قسمٍ آخر أولاً.
                    </Typography>
                    {confirmDelete && (confirmDelete.employeeCount > 0 || confirmDelete.childCount > 0) && (
                        <Alert severity="warning" sx={{ mt: 1.5 }}>
                            مربوط الآن بـ{confirmDelete.employeeCount > 0 ? ` ${confirmDelete.employeeCount} موظف` : ''}
                            {confirmDelete.childCount > 0 ? ` و${confirmDelete.childCount} قسم فرعي` : ''} — الحذف مرفوض.
                        </Alert>
                    )}
                </DialogContent>
                <DialogActions>
                    <Button onClick={() => setConfirmDelete(null)}>إلغاء</Button>
                    <Button color="error" variant="contained" onClick={() => confirmDelete && remove(confirmDelete)}>حذف</Button>
                </DialogActions>
            </Dialog>
        </Box>
    );
}

function Meta({ label, value }: { label: string; value: string }) {
    return (
        <Box>
            <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
            <Typography variant="body2" fontWeight={600}>{value}</Typography>
        </Box>
    );
}
