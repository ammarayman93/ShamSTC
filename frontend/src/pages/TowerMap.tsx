import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
    Alert, Box, Chip, FormControlLabel, IconButton, LinearProgress, Paper, Switch, Typography,
} from '@mui/material';
import { CellTower as TowerIcon, Refresh as RefreshIcon } from '@mui/icons-material';
import api from '../services/api';
import { startIdlePoll } from '../services/idlePoll';
import { useAuth } from '../context/AuthContext';
import MapSvg from '../components/map/MapSvg';
import TowerCard from '../components/map/TowerCard';
import { HEALTH, HEALTH_LEGEND, healthOf } from '../theme/health';

const REFRESH_MS = 60000;

export default function TowerMap() {
    const navigate = useNavigate();
    const { isAdmin, hasPermission } = useAuth();
    const canView = isAdmin || hasPermission('network.monitor');

    const [data, setData] = useState<any>(null);
    const [loading, setLoading] = useState(true);
    const [error, setError] = useState('');
    const [selected, setSelected] = useState<number | null>(null);
    const [auto, setAuto] = useState(false);

    const load = useCallback(async (silent = false) => {
        if (!canView) {
            setError('لا تملك صلاحية «لوحة المرور وخريطة الشبكة»');
            setLoading(false);
            return;
        }
        if (!silent) setLoading(true);
        try {
            const m = await api.get('/network/map');
            setData(m?.data?.data ?? null);
            setError('');
        } catch (e: any) {
            setError(e?.response?.data?.message || 'فشل قراءة الخريطة — تحقق من اتصال قاعدة RADIUS');
        } finally {
            setLoading(false);
        }
    }, [canView]);

    useEffect(() => { load(); }, [load]);
    useEffect(() => {
        if (!auto) return undefined;
        return startIdlePoll(() => load(true), REFRESH_MS);
    }, [auto, load]);

    if (!canView) {
        return (
            <Box>
                <Typography variant="h4" fontWeight={700} gutterBottom>خريطةُ الأبراجِ</Typography>
                <Alert severity="warning">هذه الخريطة تحتاج صلاحية «لوحة المرور وخريطة الشبكة» — تواصل مع المدير.</Alert>
            </Box>
        );
    }

    const towers: any[] = data?.towers ?? [];
    const unlocated: any[] = data?.unlocated ?? [];
    const edges: any[] = data?.links ?? [];
    const s = data?.stats ?? {};
    const sel = selected == null ? null : towers.find((t) => t.id === selected) ?? null;

    return (
        <Box data-testid="map-root">
            <Box display="flex" justifyContent="space-between" alignItems="flex-start" mb={1.5} flexWrap="wrap" gap={1}>
                <Box>
                    <Typography variant="h4" fontWeight={700}>خريطةُ الأبراجِ</Typography>
                    <Typography variant="body2" color="text.secondary">
                        إحداثياتُ الجردِ وجلساتُ radacct الحيّةُ في رقعةٍ واحدةٍ — قراءةٌ لا تأمرُ شيئاً ولا تلمسُ راوتراً
                    </Typography>
                </Box>
                <Box display="flex" gap={1} alignItems="center" flexWrap="wrap">
                    <FormControlLabel control={<Switch checked={auto} onChange={(e) => setAuto(e.target.checked)} size="small" />}
                        label={<Typography variant="body2">تحديث كل دقيقة</Typography>} />
                    <IconButton onClick={() => load()} aria-label="تحديث"><RefreshIcon /></IconButton>
                </Box>
            </Box>

            {error && <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError('')}>{error}</Alert>}
            {loading && !data ? <LinearProgress sx={{ mb: 2 }} /> : null}
            {data?.note && <Alert severity="info" sx={{ mb: 2 }}>{data.note}</Alert>}
            {data && data.bounds == null && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                    لا برجَ واحدٍ بإحداثياتٍ — الخريطةُ تحتاجُ خطَّ العرضِ والطولَ في «الأبراجُ وتقريرُ 360».
                </Alert>
            )}
            {data?.bounds?.spread && (
                <Alert severity="info" sx={{ mb: 2 }}>
                    برجٌ واحدٌ فقط بإحداثياتٍ: الرقعةُ مُوسَّطةٌ حولَهُ، فلا تُفسِّرِ المسافةَ بينَ نقطتينِ جغرافيا.
                </Alert>
            )}

            {data && (
                <Box display="grid" gap={2} gridTemplateColumns={{ xs: '1fr', lg: '2fr 1fr' }}>
                    <Paper sx={{ p: 1, borderRadius: 3, overflow: 'hidden' }}>
                        <Box p={1.5} display="flex" gap={1} flexWrap="wrap">
                            <Chip size="small" icon={<TowerIcon />} label={`${s.towers ?? 0} برجاً`} variant="outlined" />
                            <Chip size="small" label={`${s.located ?? 0} على الخريطة`} variant="outlined" />
                            <Chip size="small" color={s.unlocated ? 'warning' : 'default'}
                                label={`${s.unlocated ?? 0} بلا إحداثيات`} variant="outlined" />
                            <Chip size="small" label={`${s.onlineRouters ?? 0}/${s.routers ?? 0} راوتراً حياً`} variant="outlined" />
                            <Chip size="small" label={`${s.accessPoints ?? 0} نقطة وصول`} variant="outlined" />
                            <Chip size="small" color={s.downLinks ? 'error' : 'default'}
                                label={`${s.downLinks ?? 0} وصلة ساقطة من ${s.links ?? 0}`} variant="outlined" />
                            <Chip size="small" label={`${s.onlineSessions ?? 0} جلسة حيّة`} variant="outlined" />
                        </Box>
                        <MapSvg towers={towers} edges={edges} bounds={data.bounds} selected={selected} onSelect={setSelected} />
                        <Box px={2} pb={1} display="flex" gap={1.5} flexWrap="wrap" alignItems="center">
                            {HEALTH_LEGEND.map((k) => (
                                <Box key={k} display="flex" alignItems="center" gap={.5} data-testid={`legend-${k}`}>
                                    <Box sx={{ width: 10, height: 10, borderRadius: '50%', bgcolor: HEALTH[k].color }} />
                                    <Typography variant="caption" color="text.secondary">{HEALTH[k].label}</Typography>
                                </Box>
                            ))}
                            <Typography variant="caption" color="text.secondary">
                                · حجمُ الدائرةِ بعددِ الجلساتِ الحيّةِ · النقطةُ الخضراءُ الصغيرةُ راوترٌ حيٌّ حولَ البرجِ
                                والمربّعاتُ رماديّةٌ تُعَدُّ نقاطَ وصولِهِ (عدٌّ لا موقعٌ) · الخطُّ المتقطّعُ وصلةٌ احتياطيةٌ
                            </Typography>
                        </Box>
                    </Paper>

                    <Box display="grid" gap={2} alignContent="start">
                        {sel
                            ? <TowerCard tower={sel} edges={edges.filter((e) => e.fromTowerId === sel.id || e.toTowerId === sel.id)} navigate={navigate} />
                            : (
                                <Paper sx={{ p: 2, borderRadius: 3 }}>
                                    <Typography variant="subtitle2" fontWeight={700} gutterBottom>اخترْ برجاً من الخريطةِ</Typography>
                                    <Typography variant="body2" color="text.secondary">
                                        كلُّ دائرةٍ برجٌ لهُ إحداثياتٌ؛ حولَها راوتراتُهُ ونقاطُ وصولِهِ، وداخلَها ما عليهِ الآنَ
                                        من جلساتٍ. الدوائرُ المتلاصقةُ أبراجٌ متقاربةٌ جغرافياً لا خطأً في الحسابِ — قرِّبْ لتفرّجَها.
                                    </Typography>
                                </Paper>
                            )}

                        {unlocated.length > 0 && (
                            <Paper sx={{ p: 2, borderRadius: 3 }}>
                                <Typography variant="subtitle2" fontWeight={700} gutterBottom>
                                    أبراجٌ بلا إحداثياتٍ ({unlocated.length})
                                </Typography>
                                <Typography variant="caption" color="text.secondary" display="block" mb={1}>
                                    موجودةٌ في الجردِ لكنّها لا تظهرُ على الخريطةِ — لا تُخفى، بل تُنتظرُ
                                </Typography>
                                {unlocated.map((u: any) => {
                                    const h = healthOf(u.health);
                                    return (
                                        <Box key={u.id} display="flex" justifyContent="space-between" alignItems="center" py={.5}>
                                            <Box display="flex" alignItems="center" gap={1}>
                                                <Box sx={{ width: 8, height: 8, borderRadius: '50%', bgcolor: h.color }} />
                                                <Typography variant="body2">{u.name}</Typography>
                                            </Box>
                                            <Typography variant="caption" color="text.secondary">
                                                {u.routers} راوتر · {u.onlineSessions} جلسة
                                            </Typography>
                                        </Box>
                                    );
                                })}
                                <Box mt={1}>
                                    <Chip size="small" variant="outlined" label="أضِف الإحداثياتِ من «الأبراج»"
                                        onClick={() => navigate('/towers')} />
                                </Box>
                            </Paper>
                        )}
                    </Box>
                </Box>
            )}
        </Box>
    );
}
