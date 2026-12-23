import {
    Box, Chip, Divider, Paper, Typography,
} from '@mui/material';
import {
    Cable as CableIcon, CellTower as ApIcon, Person as PersonIcon, Speed as SpeedIcon,
} from '@mui/icons-material';
import { healthOf } from '../../theme/health';

function Kv({ icon, label, value }: any) {
    return (
        <Box display="flex" alignItems="center" gap={1}>
            {icon}
            <Box>
                <Typography variant="caption" color="text.secondary" display="block">{label}</Typography>
                <Typography variant="body2" fontWeight={700}>{value ?? 0}</Typography>
            </Box>
        </Box>
    );
}

export default function TowerCard({ tower, edges, navigate }: any) {
    const h = healthOf(tower.health);
    return (
        <Paper sx={{ p: 2, borderRadius: 3 }}>
            <Box display="flex" justifyContent="space-between" alignItems="center" mb={1}>
                <Typography variant="subtitle1" fontWeight={800}>{tower.name}</Typography>
                <Chip size="small" sx={{ color: '#fff', bgcolor: h.color, fontWeight: 700 }} label={h.label} />
            </Box>
            <Typography variant="caption" color="text.secondary" display="block" sx={{ direction: 'ltr', textAlign: 'start' }}>
                {[tower.code, tower.region, `${Number(tower.lat).toFixed(5)}, ${Number(tower.lng).toFixed(5)}`]
                    .filter(Boolean).join(' · ')}
            </Typography>
            <Divider sx={{ my: 1.5 }} />
            <Box display="grid" gridTemplateColumns="1fr 1fr" gap={1} mb={1.5}>
                <Kv icon={<SpeedIcon />} label="جلسات حيّة" value={tower.onlineSessions} />
                <Kv icon={<PersonIcon />} label="مستخدمون" value={tower.onlineUsers} />
                <Kv icon={<CableIcon />} label="وصلات" value={tower.linkCount} />
                <Kv icon={<ApIcon />} label="نقاط وصول" value={tower.accessPoints} />
                <Kv label="استهلاك ٢٤س" value={tower.bytes24h} />
            </Box>
            <Typography variant="overline" color="text.secondary">راوترات البرج</Typography>
            {(tower.routers ?? []).length === 0 ? (
                <Typography variant="body2" color="text.secondary">لا راوتر مربوطاً بهذا البرج في الجرد</Typography>
            ) : tower.routers.map((r: any) => (
                <Box key={r.id} display="flex" justifyContent="space-between" alignItems="center" py={.5}>
                    <Box>
                        <Typography variant="body2">{r.name}</Typography>
                        <Typography variant="caption" color="text.secondary" sx={{ direction: 'ltr', display: 'block' }}>
                            {r.managementIp || 'بلا عنوان'}
                        </Typography>
                    </Box>
                    <Box display="flex" gap={.5} alignItems="center">
                        {r.cpu != null && <Chip size="small" variant="outlined" label={`CPU ${r.cpu}%`} />}
                        {r.memory != null && <Chip size="small" variant="outlined" label={`RAM ${r.memory}%`} />}
                        <Chip size="small" color={r.status === 'Online' ? 'success' : r.status === 'Offline' ? 'error' : 'default'}
                            label={r.stale ? `${r.status || '—'} · قديم` : (r.status || '—')} />
                    </Box>
                </Box>
            ))}
            {(edges ?? []).length > 0 && (
                <>
                    <Divider sx={{ my: 1.5 }} />
                    <Typography variant="overline" color="text.secondary">الوصلات</Typography>
                    {edges.map((e: any) => {
                        const eh = healthOf(e.health);
                        return (
                            <Box key={e.id} display="flex" justifyContent="space-between" py={.5}>
                                <Typography variant="body2">{e.name}{e.isBackup ? ' (احتياط)' : ''}</Typography>
                                <Box display="flex" gap={1} alignItems="center">
                                    <Typography variant="caption" color="text.secondary">
                                        {e.utilizationPercent != null ? `${e.utilizationPercent}%` : '—'}
                                    </Typography>
                                    <Chip size="small" sx={{ color: '#fff', bgcolor: eh.color }} label={eh.label} />
                                </Box>
                            </Box>
                        );
                    })}
                </>
            )}
            <Box mt={1.5} display="flex" gap={1} flexWrap="wrap">
                <Chip size="small" variant="outlined" label="تقرير البرج 360" onClick={() => navigate('/towers')} />
                <Chip size="small" variant="outlined" label="جلسات البرج" onClick={() => navigate('/radius-sessions')} />
                <Chip size="small" variant="outlined" label="لوحة المرور" onClick={() => navigate('/network-traffic')} />
            </Box>
        </Paper>
    );
}
