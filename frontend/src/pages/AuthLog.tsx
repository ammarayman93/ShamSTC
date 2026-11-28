import { Box, Button, Stack, Typography } from '@mui/material';
import { ArrowBack as BackIcon, Security as SecurityIcon } from '@mui/icons-material';
import { useNavigate } from 'react-router-dom';
import AuthAuditPanel from '../components/AuthAuditPanel';

export default function AuthLog() {
    const navigate = useNavigate();

    return (
        <Box sx={{ direction: 'rtl', maxWidth: 1400, mx: 'auto' }}>
            <Stack direction="row" alignItems="center" spacing={1.5} sx={{ mb: 2, flexWrap: 'wrap', gap: 1.5 }}>
                <SecurityIcon color="primary" />
                <Typography variant="h4" sx={{ fontWeight: 700 }}>الدخول والتفعيل</Typography>
                <Typography variant="caption" color="text.secondary" sx={{ maxWidth: 620 }}>
                    من دخل، ومن خمّن، ومن قُفل، وأي رابط تفعيل صُدّر أو استُهلك — مع فكّ القفل اليدوي وسحب الرابط.
                </Typography>
                <Box sx={{ flexGrow: 1 }} />
                <Button size="small" startIcon={<BackIcon />} onClick={() => navigate('/audit')}>
                    سجل التدقيق الكامل
                </Button>
            </Stack>

            <AuthAuditPanel />
        </Box>
    );
}
