import { Typography } from '@mui/material';
import { useTheme } from '@mui/material/styles';
import type { SxProps, Theme } from '@mui/material/styles';

// قفل العلامة (wordmark) مطابق للشعار: SHAM ذهبي + TECH فضي، والنص لاتيني فلا يُقرأ RTL
function brandTones(mode: Theme['palette']['mode']) {
    // الفضي والذهبي الفاتح يختفيان على الخلفية البيضاء، فننتقل لدرجاتهما الداكنة من اللوحة نفسها
    return mode === 'light'
        ? { gold: '#855300', silver: '#5f6065' }
        : { gold: '#ECB212', silver: '#C4C6C9' };
}

export function BrandMark({ sx, ...rest }: { sx?: SxProps<Theme>; onClick?: () => void }) {
    const theme = useTheme();
    const { gold, silver } = brandTones(theme.palette.mode);

    return (
        <Typography
            component="span"
            dir="ltr"
            sx={{ fontWeight: 800, lineHeight: 1.1, whiteSpace: 'nowrap', ...sx }}
            {...rest}
        >
            <span style={{ color: gold }}>SHAM</span>{' '}
            <span style={{ color: silver }}>TECH</span>
        </Typography>
    );
}

export function BrandTagline({ sx }: { sx?: SxProps<Theme> }) {
    const theme = useTheme();

    return (
        <Typography
            component="span"
            dir="ltr"
            sx={{
                fontSize: '0.6rem',
                fontWeight: 600,
                letterSpacing: '0.22em',
                color: theme.palette.text.secondary,
                whiteSpace: 'nowrap',
                ...sx,
            }}
        >
            CONNECT • INNOVATE • EMPOWER
        </Typography>
    );
}
